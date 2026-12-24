using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Workers;

/// <summary>The loopback endpoint and one-time token supplied to a worker launch.</summary>
/// <param name="Port">The loopback TCP port on which the app listens.</param>
/// <param name="Token">The one-time token the worker must send in its hello message.</param>
public sealed record WorkerLaunch(int Port, string Token);

/// <summary>
/// An <see cref="ICaptionSource"/> that receives captions from one worker over
/// a loopback TCP connection. The worker is launched by the supplied delegate;
/// this class never starts a process itself.
/// </summary>
public sealed class WorkerCaptionSource : ICaptionSource
{
    private const string StartTimeoutMessage = "The caption worker did not answer in time.";
    private const string UnexpectedEndMessage = "The caption worker ended unexpectedly.";
    private const string StartupErrorMessage = "The caption worker could not be started.";
    private const string WorkerErrorMessage = "The caption worker reported an error.";

    private readonly Func<WorkerLaunch, CancellationToken, Task> _launch;
    private readonly TimeSpan _startTimeout;
    private readonly TimeSpan _stopTimeout;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _sync = new();
    private Run? _run;
    private bool _hiddenRequested;
    private bool _hiddenValue;

    /// <summary>Creates a caption source for one separately launched worker.</summary>
    public WorkerCaptionSource(
        string workerId,
        Func<WorkerLaunch, CancellationToken, Task> launch,
        TimeSpan startTimeout,
        TimeSpan stopTimeout)
    {
        ArgumentNullException.ThrowIfNull(workerId);
        ArgumentNullException.ThrowIfNull(launch);
        WorkerId = workerId;
        _launch = launch;
        _startTimeout = startTimeout;
        _stopTimeout = stopTimeout;
    }

    /// <inheritdoc/>
    public string WorkerId { get; }

    /// <inheritdoc/>
    public event EventHandler<CaptionSnapshot>? SnapshotObserved;

    /// <summary>
    /// Raised once when a ready worker reports an error or its connection ends
    /// without a requested stop.
    /// </summary>
    public event EventHandler<string>? Lost;

    /// <summary>Remembers the engine visibility and sends it while the worker is running.</summary>
    public async Task SetEngineHiddenAsync(bool hidden)
    {
        try
        {
            Task write;
            lock (_sync)
            {
                _hiddenRequested = true;
                _hiddenValue = hidden;
                Run? run = _run;
                if (run is null || !run.Ready || run.Stopping || run.StopReceived)
                {
                    return;
                }

                // State and enqueue are one linearization point, so concurrent
                // visibility calls cannot be reordered before they reach the tail.
                write = WriteMessageAsync(run, hidden ? "hide" : "show", requireRunning: true);
            }

            // The queued write stays in order even if this caller's wait expires.
            // StopAsync or DisposeAsync cancels the run and releases the queue.
            await write.WaitAsync(_stopTimeout).ConfigureAwait(false);
        }
        catch
        {
            // A slow or gone worker must not make visibility a failing operation.
        }
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        Run? run = null;
        try
        {
            lock (_sync)
            {
                if (_run is not null)
                {
                    throw new InvalidOperationException("The caption source is already started; stop it before starting it again.");
                }

                TcpListener listener = new(IPAddress.Loopback, 0);
                try
                {
                    listener.Start();
                }
                catch
                {
                    listener.Stop();
                    throw;
                }

                run = new Run(listener, NewToken());
                _run = run;
            }

            run.WorkerTask = Task.Run(() => RunAsync(run));
            try
            {
                // The launch token belongs to this run, so StopAsync also asks
                // a long-lived launch delegate to finish. Observe the task from
                // the outset; it may outlive a successful StartAsync.
                Task launchTask;
                try
                {
                    launchTask = _launch(new WorkerLaunch(run.Port, run.Token), run.Cancellation.Token)
                        ?? throw new InvalidOperationException(StartupErrorMessage);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (WorkerLaunchException)
                {
                    // This exception is the explicit safe launch-error channel.
                    throw;
                }
                catch
                {
                    // A launch exception can contain launch details or the token.
                    // Do not propagate those details to callers.
                    throw new InvalidOperationException(StartupErrorMessage);
                }

                _ = launchTask.ContinueWith(
                    task => ObserveLaunchFailure(run, task),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_startTimeout);
                bool started = await run.Started.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
                if (!started)
                {
                    throw run.StartError ?? new InvalidOperationException(StartupErrorMessage);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (run is not null)
                {
                    await AbortRunAsync(run).ConfigureAwait(false);
                    ClearRun(run);
                }

                throw new TimeoutException(StartTimeoutMessage);
            }
            catch
            {
                if (run is not null)
                {
                    await AbortRunAsync(run).ConfigureAwait(false);
                    ClearRun(run);
                }

                throw;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Run? run;
            lock (_sync)
            {
                run = _run;
                if (run is not null)
                {
                    // Mark this before writing stop so the read loop suppresses
                    // both events for the remainder of the requested shutdown.
                    run.Stopping = true;
                }
            }

            if (run is null)
            {
                return;
            }
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_stopTimeout);

                if (!run.Closed.Task.IsCompleted && run.Stream is not null)
                {
                    try
                    {
                        await WriteMessageAsync(run, "stop")
                            .WaitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // The stop timeout expires below; the connection is
                        // closed in the finally block.
                    }
                    catch (IOException)
                    {
                        // The worker may already have closed its side.
                    }
                    catch (SocketException)
                    {
                        // The worker may already have closed its side.
                    }
                    catch (ObjectDisposedException)
                    {
                        // The worker may already have closed its side.
                    }
                }

                await run.Closed.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A worker that does not close within stopTimeout is closed by
                // the app below. Stopping is still a successful operation.
            }
            catch (IOException)
            {
                // The connection was already gone.
            }
            catch (SocketException)
            {
                // The connection was already gone.
            }
            catch (ObjectDisposedException)
            {
                // The connection was already gone.
            }
            finally
            {
                run.Stopping = true;
                CloseRun(run);
                StopListener(run);

                if (run.WorkerTask is not null)
                {
                    try
                    {
                        await run.WorkerTask.ConfigureAwait(false);
                    }
                    catch
                    {
                        // RunAsync handles protocol and socket failures. This
                        // is only a final cleanup guard.
                    }
                }

                ClearRun(run);
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private static string NewToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static bool TokensEqual(string? actual, string expected)
    {
        if (actual is null)
        {
            return false;
        }

        byte[] actualBytes = Encoding.UTF8.GetBytes(actual);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        return actualBytes.Length == expectedBytes.Length &&
            CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    private async Task RunAsync(Run run)
    {
        try
        {
            (TcpClient client, StreamReader reader) = await AcceptHelloAsync(run).ConfigureAwait(false);
            run.Client = client;
            run.Stream = client.GetStream();
            run.Reader = reader;
            StopListener(run);

            // The listener is now closed: this connection is the one worker.
            // Until ready, only an error is actionable; other messages are
            // ignored while the worker completes its handshake.
            while (true)
            {
                string? line = await reader.ReadLineAsync(run.Cancellation.Token).ConfigureAwait(false);
                if (line is null)
                {
                    throw new InvalidOperationException("The caption worker ended before it was ready.");
                }

                WorkerMessage? message = WorkerMessage.Parse(line);
                if (message?.Kind == "error")
                {
                    run.StartError ??= new InvalidOperationException(message.Text ?? WorkerErrorMessage);
                    throw run.StartError;
                }

                if (message?.Kind == "ready")
                {
                    lock (_sync)
                    {
                        run.Ready = true;
                        if (_hiddenRequested)
                        {
                            // Use the same bounded path as a running request. The
                            // reentrant lock keeps it ahead of a concurrent call.
                            _ = SetEngineHiddenAsync(_hiddenValue);
                        }
                    }

                    run.Started.TrySetResult(true);
                    break;
                }
            }

            await ReadMessagesAsync(run, reader).ConfigureAwait(false);
        }
        catch
        {
            if (!run.Ready)
            {
                run.StartError ??= new InvalidOperationException(StartupErrorMessage);
                run.Started.TrySetResult(false);
            }
            else if (!run.Stopping)
            {
                RaiseLost(run, null);
            }
        }
        finally
        {
            if (!run.Ready)
            {
                run.StartError ??= new InvalidOperationException(StartupErrorMessage);
                run.Started.TrySetResult(false);
            }

            StopListener(run);
            try
            {
                run.Reader?.Dispose();
            }
            catch
            {
                // The socket may already be closed.
            }

            try
            {
                run.Client?.Close();
            }
            catch
            {
                // The socket may already be closed.
            }

            run.Closed.TrySetResult(true);
        }
    }

    private static async Task<(TcpClient Client, StreamReader Reader)> AcceptHelloAsync(Run run)
    {
        TcpListener listener = run.Listener ?? throw new InvalidOperationException(StartupErrorMessage);
        using CancellationTokenSource candidateCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(run.Cancellation.Token);
        var candidates = new List<HelloCandidate>();
        var accepted = new TaskCompletionSource<HelloCandidate>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool handedOff = false;

        try
        {
            while (true)
            {
                if (accepted.Task.IsCompleted)
                {
                    HelloCandidate winner = await accepted.Task.ConfigureAwait(false);
                    handedOff = true;
                    return (winner.Client, winner.Reader);
                }

                Task<TcpClient> acceptTask = listener.AcceptTcpClientAsync(candidateCancellation.Token).AsTask();
                Task completed = await Task.WhenAny(acceptTask, accepted.Task).ConfigureAwait(false);
                if (completed == accepted.Task)
                {
                    _ = CloseAcceptedConnectionAsync(acceptTask);
                    HelloCandidate winner = await accepted.Task.ConfigureAwait(false);
                    handedOff = true;
                    return (winner.Client, winner.Reader);
                }

                TcpClient client;
                try
                {
                    client = await acceptTask.ConfigureAwait(false);
                }
                catch
                {
                    if (accepted.Task.IsCompleted)
                    {
                        HelloCandidate winner = await accepted.Task.ConfigureAwait(false);
                        handedOff = true;
                        return (winner.Client, winner.Reader);
                    }

                    throw;
                }

                if (accepted.Task.IsCompleted)
                {
                    client.Dispose();
                    HelloCandidate winner = await accepted.Task.ConfigureAwait(false);
                    handedOff = true;
                    return (winner.Client, winner.Reader);
                }

                HelloCandidate? candidate = null;
                try
                {
                    candidate = new HelloCandidate(client);
                }
                catch
                {
                    client.Dispose();
                    continue;
                }

                candidates.Add(candidate);
                _ = ReadHelloAsync(run, candidate, candidateCancellation.Token, accepted);
            }
        }
        catch
        {
            // A valid hello may close the listener while the next accept is
            // being created. The first valid hello still wins that race.
            if (!accepted.Task.IsCompletedSuccessfully)
            {
                throw;
            }

            HelloCandidate winner = accepted.Task.Result;
            handedOff = true;
            return (winner.Client, winner.Reader);
        }
        finally
        {
            candidateCancellation.Cancel();
            StopListener(run);
            HelloCandidate? winner = accepted.Task.IsCompletedSuccessfully
                ? accepted.Task.Result
                : null;
            foreach (HelloCandidate candidate in candidates)
            {
                if (!handedOff || !ReferenceEquals(candidate, winner))
                {
                    candidate.Dispose();
                }
            }
        }
    }

    private static async Task ReadHelloAsync(
        Run run,
        HelloCandidate candidate,
        CancellationToken cancellationToken,
        TaskCompletionSource<HelloCandidate> accepted)
    {
        bool keep = false;
        try
        {
            string? line = await candidate.Reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            WorkerMessage? hello = line is null ? null : WorkerMessage.Parse(line);
            if (hello?.Kind == "hello" && TokensEqual(hello.Token, run.Token))
            {
                keep = accepted.TrySetResult(candidate);
                if (keep)
                {
                    // Close the listener as soon as the one worker is known,
                    // rather than waiting for another accept to finish.
                    StopListener(run);
                }
            }
        }
        catch
        {
            // Invalid, reset, or cancelled candidates are not the worker.
        }
        finally
        {
            if (!keep)
            {
                candidate.Dispose();
            }
        }
    }

    private static async Task CloseAcceptedConnectionAsync(Task<TcpClient> acceptTask)
    {
        try
        {
            (await acceptTask.ConfigureAwait(false)).Dispose();
        }
        catch
        {
            // The listener was closed after another candidate won.
        }
    }

    private async Task ReadMessagesAsync(Run run, StreamReader reader)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(run.Cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (run.Cancellation.IsCancellationRequested)
            {
                // Cancellation caused by a failed launch is an unexpected loss.
                // A requested stop has already marked Stopping and is silent.
                if (!run.Stopping && !run.StopReceived)
                {
                    RaiseLost(run, null);
                }

                return;
            }

            if (line is null)
            {
                if (!run.Stopping && !run.StopReceived)
                {
                    RaiseLost(run, null);
                }

                return;
            }

            WorkerMessage? message = WorkerMessage.Parse(line);
            if (message is null || run.Stopping)
            {
                continue;
            }

            switch (message.Kind)
            {
                case "caption":
                    if (message.Text is not null && message.TimeUtc is { } timeUtc)
                    {
                        RaiseSnapshot(new CaptionSnapshot(WorkerId, message.Text, timeUtc));
                    }

                    break;
                case "error":
                    RaiseLost(run, message.Text);
                    return;
                case "stop":
                    // A worker can also end the protocol with stop. It is a
                    // requested end, not an unexpected connection loss.
                    run.StopReceived = true;
                    return;
            }
        }
    }

    private Task WriteMessageAsync(Run run, string kind, bool requireRunning = false)
    {
        lock (_sync)
        {
            if (requireRunning &&
                (!ReferenceEquals(_run, run) || !run.Ready || run.Stopping || run.StopReceived ||
                 run.Closed.Task.IsCompleted || run.Cancellation.IsCancellationRequested))
            {
                return Task.CompletedTask;
            }

            // This task is the per-run write lock. Enqueueing under _sync keeps
            // hide/show/stop writes in call order, including when a write waits.
            Task previous = run.WriteTail;
            Task write = WriteQueuedMessageAsync(run, kind, requireRunning, previous);
            run.WriteTail = write;
            return write;
        }
    }

    private async Task WriteQueuedMessageAsync(
        Run run, string kind, bool requireRunning, Task previous)
    {
        try
        {
            // Wait for the actual earlier write, not just a timeout. If this run
            // is cancelled, skip this write rather than letting it overtake one.
            await previous.WaitAsync(run.Cancellation.Token).ConfigureAwait(false);
            if (run.Cancellation.IsCancellationRequested)
            {
                return;
            }

            if (requireRunning)
            {
                lock (_sync)
                {
                    if (!ReferenceEquals(_run, run) || !run.Ready ||
                        run.Closed.Task.IsCompleted || run.Cancellation.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }

            if (run.Stream is { } stream)
            {
                WorkerMessage message = new(kind);
                byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonLine());
                await stream.WriteAsync(bytes.AsMemory(), run.Cancellation.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // The worker may be gone or slow; every caller observes completion.
        }
    }

    private void ObserveLaunchFailure(Run run, Task launchTask)
    {
        // Reading Exception observes a fault even when this run is already
        // stopping and the continuation has nothing else to do.
        if (launchTask.IsFaulted)
        {
            _ = launchTask.Exception;
        }

        if (!launchTask.IsFaulted && !launchTask.IsCanceled ||
            run.Stopping || run.Closed.Task.IsCompleted)
        {
            return;
        }

        if (!run.Ready)
        {
            // Only the explicit safe launch-error channel may be exposed. Other
            // exceptions can contain the one-time token or launch details.
            WorkerLaunchException? safeError = launchTask.Exception?.GetBaseException() as WorkerLaunchException;
            if (safeError is not null)
            {
                run.StartError = safeError;
            }
            else
            {
                run.StartError ??= new InvalidOperationException(StartupErrorMessage);
            }

            run.Started.TrySetResult(false);
            return;
        }

        // A long-lived launch task can fail without closing its socket. Cancel
        // and close the connection; RunAsync raises Lost on that loop, keeping
        // event delivery ordered with StopAsync.
        try
        {
            run.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run was already cleaned up.
        }

        try
        {
            run.Client?.Close();
        }
        catch
        {
            // The socket may already be closed; cancellation still ends the read.
        }
    }

    private void RaiseSnapshot(CaptionSnapshot snapshot)
    {
        Delegate[]? subscribers = SnapshotObserved?.GetInvocationList();
        if (subscribers is null)
        {
            return;
        }

        foreach (Delegate subscriber in subscribers)
        {
            try
            {
                ((EventHandler<CaptionSnapshot>)subscriber)(this, snapshot);
            }
            catch
            {
                // One subscriber must not end the connection or block the others.
            }
        }
    }

    private void RaiseLost(Run run, string? text)
    {
        if (run.Stopping || run.StopReceived ||
            Interlocked.Exchange(ref run.LostRaised, 1) != 0)
        {
            return;
        }

        Delegate[]? subscribers = Lost?.GetInvocationList();
        if (subscribers is null)
        {
            return;
        }

        foreach (Delegate subscriber in subscribers)
        {
            try
            {
                ((EventHandler<string>)subscriber)(this, text ?? UnexpectedEndMessage);
            }
            catch
            {
                // A Lost subscriber cannot keep the connection or cleanup alive.
            }
        }
    }

    private static void CloseRun(Run run)
    {
        try
        {
            run.Cancellation.Cancel();
        }
        catch
        {
            // The run may already be cleaned up.
        }

        try
        {
            run.Client?.Close();
        }
        catch
        {
            // The socket may already be closed.
        }
    }

    private static void StopListener(Run run)
    {
        TcpListener? listener = run.Listener;
        run.Listener = null;
        try
        {
            listener?.Stop();
        }
        catch
        {
            // The listener may already have been stopped.
        }
    }

    private static async Task AbortRunAsync(Run run)
    {
        run.Stopping = true;
        try
        {
            run.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The run was already cleaned up.
        }

        StopListener(run);
        try
        {
            run.Client?.Close();
        }
        catch
        {
            // The socket may already be closed.
        }

        if (run.WorkerTask is not null)
        {
            try
            {
                await run.WorkerTask.ConfigureAwait(false);
            }
            catch
            {
                // The original startup exception is the one callers see.
            }
        }

        run.Closed.TrySetResult(true);
    }

    private void ClearRun(Run run)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
            }
        }

        run.Cancellation.Dispose();
    }

    private sealed class HelloCandidate : IDisposable
    {
        private int _disposed;

        public HelloCandidate(TcpClient client)
        {
            Client = client;
            Reader = new StreamReader(
                client.GetStream(),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                bufferSize: 1024,
                leaveOpen: true);
        }

        public TcpClient Client { get; }

        public StreamReader Reader { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                Reader.Dispose();
            }
            catch
            {
                // The socket may already be closed.
            }

            try
            {
                Client.Dispose();
            }
            catch
            {
                // The socket may already be closed.
            }
        }
    }

    private sealed class Run
    {
        public Run(TcpListener listener, string token)
        {
            Listener = listener;
            Token = token;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        public TcpListener? Listener { get; set; }

        public int Port { get; }

        public string Token { get; }

        public CancellationTokenSource Cancellation { get; } = new();

        public Task WriteTail { get; set; } = Task.CompletedTask;

        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task? WorkerTask { get; set; }

        public TcpClient? Client { get; set; }

        public Stream? Stream { get; set; }

        public StreamReader? Reader { get; set; }

        public Exception? StartError { get; set; }

        public volatile bool Ready;

        public volatile bool Stopping;

        public volatile bool StopReceived;

        public int LostRaised;
    }
}
