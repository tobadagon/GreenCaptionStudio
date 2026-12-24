using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;

namespace CaptionStudio.App.Services.Workers;

/// <summary>
/// Runs one caption worker: connects to the app, starts its engine, and forwards
/// snapshots from that engine's caption window over the loopback protocol.
/// </summary>
public sealed class CaptionWorker
{
    private const string EngineClosedMessage = "Live Captions was closed.";
    private const string WindowTimeoutMessage = "Live Captions did not open its window in time.";
    private const string GenericErrorMessage = "The caption worker failed.";
    private const string RedactedValue = "[redacted]";

    private readonly string _workerId;
    private readonly ICaptionEngine _engine;
    private readonly IUiaWindowSource _windows;
    private readonly IEngineWindowControl _windowControl;
    private readonly TimeProvider _time;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _windowTimeout;

    /// <summary>Creates a worker for one engine and one app connection.</summary>
    public CaptionWorker(
        string workerId,
        ICaptionEngine engine,
        IUiaWindowSource windows,
        TimeProvider time,
        TimeSpan pollInterval,
        TimeSpan windowTimeout,
        IEngineWindowControl windowControl)
    {
        ArgumentNullException.ThrowIfNull(workerId);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(windowControl);
        if (pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), pollInterval, "The poll interval must be positive.");
        }

        if (windowTimeout < TimeSpan.Zero && windowTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(windowTimeout), windowTimeout, "The window timeout must not be negative.");
        }

        _workerId = workerId;
        _engine = engine;
        _windows = windows;
        _windowControl = windowControl;
        _time = time;
        _pollInterval = pollInterval;
        _windowTimeout = windowTimeout;
    }

    /// <summary>
    /// Connects to the app and runs until a requested stop, a lost connection,
    /// cancellation, an engine exit, or a worker error.
    /// </summary>
    /// <returns>Zero for a requested stop, a closed connection, or cancellation;
    /// one for a connection or worker error.</returns>
    public async Task<int> RunAsync(int port, string token, CancellationToken cancellationToken)
    {
        TcpClient? client = null;
        WorkerConnection? connection = null;
        LiveCaptionsSource? source = null;
        CancellationTokenSource? runCancellation = null;
        Task? readTask = null;
        Task<bool>? engineExit = null;
        WindowVisibilityController? visibility = null;
        int? startedProcessId = null;
        bool startCalled = false;

        try
        {
            TcpClient connectingClient = new();
            client = connectingClient;
            try
            {
                await connectingClient.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return 0;
            }
            catch
            {
                // There is no connection on which to report an error. In
                // particular, do not start an engine that the app cannot use.
                return cancellationToken.IsCancellationRequested ? 0 : 1;
            }

            CancellationTokenSource run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runCancellation = run;
            visibility = new WindowVisibilityController(_windowControl, _time, _pollInterval);
            WorkerConnection activeConnection = new(connectingClient, run, visibility);
            connection = activeConnection;
            readTask = activeConnection.ReadLoopAsync();

            await activeConnection.SendAsync(new WorkerMessage("hello", token), run.Token).ConfigureAwait(false);
            if (IsStopped(activeConnection, run))
            {
                return 0;
            }

            // Stop is required even when Start itself throws: the interface
            // defines Stop as a no-op when there is no process to stop.
            startCalled = true;
            int processId;
            try
            {
                processId = _engine.Start();
                startedProcessId = processId;
                visibility?.Start(processId);
            }
            catch (InvalidOperationException exception)
            {
                if (IsStopped(activeConnection, run))
                {
                    return 0;
                }

                string safeMessage = exception.Message;
                if (!string.IsNullOrEmpty(token))
                {
                    safeMessage = safeMessage.Replace(token, RedactedValue, StringComparison.Ordinal);
                }

                await TrySendErrorAsync(
                    activeConnection,
                    safeMessage,
                    run.Token).ConfigureAwait(false);
                return ResultAfterError(activeConnection, cancellationToken);
            }

            Task<bool> engineExitTask = MonitorEngineExitAsync(run.Token);
            engineExit = engineExitTask;
            WindowWaitResult windowResult = await WaitForWindowAsync(
                processId,
                activeConnection,
                engineExitTask,
                run).ConfigureAwait(false);
            if (windowResult == WindowWaitResult.WindowFound)
            {
                visibility?.WindowFound();
            }

            if (windowResult == WindowWaitResult.Stopped)
            {
                return 0;
            }

            if (windowResult == WindowWaitResult.EngineExited)
            {
                return await EngineExitedAsync(activeConnection, run, cancellationToken).ConfigureAwait(false);
            }

            if (windowResult == WindowWaitResult.TimedOut)
            {
                if (IsStopped(activeConnection, run))
                {
                    return 0;
                }

                await TrySendErrorAsync(
                    activeConnection,
                    WindowTimeoutMessage,
                    run.Token).ConfigureAwait(false);
                return ResultAfterError(activeConnection, cancellationToken);
            }

            var snapshots = Channel.CreateUnbounded<CaptionSnapshot>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
            });
            var poller = new CaptionPoller(_workerId, _windows, _time, processId);
            LiveCaptionsSource activeSource = new(poller, _workerId, _pollInterval);
            source = activeSource;
            activeSource.SnapshotObserved += (_, snapshot) =>
            {
                snapshots.Writer.TryWrite(snapshot);
            };

            // Do not start the source until ready has been written. Its first
            // poll is immediate, so this also preserves caption message order.
            await activeConnection.SendAsync(new WorkerMessage("ready"), run.Token).ConfigureAwait(false);
            if (IsStopped(activeConnection, run))
            {
                return 0;
            }

            await activeSource.StartAsync(run.Token).ConfigureAwait(false);
            return await ForwardCaptionsAsync(
                snapshots.Reader,
                activeConnection,
                engineExitTask,
                run,
                cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectionClosedException)
        {
            return 0;
        }
        catch (OperationCanceledException) when (IsStopped(connection, runCancellation))
        {
            return 0;
        }
        catch
        {
            if (IsStopped(connection, runCancellation))
            {
                return 0;
            }

            if (connection is not null && runCancellation is not null)
            {
                await TrySendErrorAsync(
                    connection,
                    GenericErrorMessage,
                    runCancellation.Token).ConfigureAwait(false);
                return ResultAfterError(connection, cancellationToken);
            }

            return 1;
        }
        finally
        {
            // Cancel timers and the source loop first. The required cleanup
            // order below is still source stop, engine stop, connection close.
            if (runCancellation is not null)
            {
                try
                {
                    runCancellation.Cancel();
                }
                catch
                {
                    // Cleanup must continue even if a cancellation callback fails.
                }
            }

            if (source is not null)
            {
                try
                {
                    await source.StopAsync().ConfigureAwait(false);
                }
                catch
                {
                    // The engine still has to be stopped and the socket closed.
                }
            }

            if (startCalled)
            {
                if (startedProcessId is int processId && visibility is not null)
                {
                    try
                    {
                        await visibility.RestoreHiddenAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // A failing visibility control must not prevent engine cleanup.
                    }
                }

                try
                {
                    _engine.Stop();
                }
                catch
                {
                    // A failing engine stop must not leave the app waiting on a
                    // connection that remains open.
                }
            }

            visibility?.Dispose();

            try
            {
                connection?.Close();
            }
            catch
            {
                // The socket may already be closed.
            }

            try
            {
                client?.Dispose();
            }
            catch
            {
                // The socket may already be closed.
            }

            if (readTask is not null)
            {
                try
                {
                    await readTask.ConfigureAwait(false);
                }
                catch
                {
                    // ReadLoopAsync handles protocol and socket failures.
                }
            }

            if (engineExit is not null)
            {
                try
                {
                    await engineExit.ConfigureAwait(false);
                }
                catch
                {
                    // The main loop has already handled an engine-exit failure.
                }
            }

            runCancellation?.Dispose();
        }
    }

    private async Task<bool> MonitorEngineExitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_engine.HasExited)
            {
                return true;
            }

            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<WindowWaitResult> WaitForWindowAsync(
        int processId,
        WorkerConnection connection,
        Task<bool> engineExit,
        CancellationTokenSource runCancellation)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(runCancellation.Token);
        timeout.CancelAfter(_windowTimeout);
        try
        {
            while (true)
            {
                if (IsStopped(connection, runCancellation))
                {
                    return WindowWaitResult.Stopped;
                }

                if (engineExit.IsCompleted)
                {
                    await engineExit.ConfigureAwait(false);
                    return WindowWaitResult.EngineExited;
                }

                if (timeout.IsCancellationRequested)
                {
                    return WindowWaitResult.TimedOut;
                }

                // The process id comes only from this worker's Start call. Never
                // use the nullable, any-process search offered by IUiaWindowSource.
                ICaptionWindow? window = null;
                try
                {
                    window = _windows.FindCaptionWindow(processId);
                }
                catch
                {
                    // UI Automation can throw while the window is opening.
                    // Treat that as not found yet and search again.
                }

                if (IsStopped(connection, runCancellation))
                {
                    return WindowWaitResult.Stopped;
                }

                if (engineExit.IsCompleted)
                {
                    await engineExit.ConfigureAwait(false);
                    return WindowWaitResult.EngineExited;
                }

                if (timeout.IsCancellationRequested)
                {
                    return WindowWaitResult.TimedOut;
                }

                if (window is not null)
                {
                    return WindowWaitResult.WindowFound;
                }

                Task delay = Task.Delay(_pollInterval, timeout.Token);
                Task completed = await Task.WhenAny(delay, connection.EndedTask, engineExit).ConfigureAwait(false);
                if (completed == connection.EndedTask || IsStopped(connection, runCancellation))
                {
                    return WindowWaitResult.Stopped;
                }

                if (completed == engineExit)
                {
                    await engineExit.ConfigureAwait(false);
                    return WindowWaitResult.EngineExited;
                }

                try
                {
                    await delay.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (IsStopped(connection, runCancellation))
                    {
                        return WindowWaitResult.Stopped;
                    }

                    if (engineExit.IsCompleted)
                    {
                        await engineExit.ConfigureAwait(false);
                        return WindowWaitResult.EngineExited;
                    }

                    if (timeout.IsCancellationRequested)
                    {
                        return WindowWaitResult.TimedOut;
                    }

                    throw;
                }
            }
        }
        finally
        {
            try
            {
                // Also cancel a delay which lost a race to stop or engine exit.
                timeout.Cancel();
            }
            catch
            {
                // The timeout may already be disposed by a cancellation callback.
            }
        }
    }

    private async Task<int> ForwardCaptionsAsync(
        ChannelReader<CaptionSnapshot> snapshots,
        WorkerConnection connection,
        Task<bool> engineExit,
        CancellationTokenSource runCancellation,
        CancellationToken callerCancellationToken)
    {
        while (true)
        {
            if (IsStopped(connection, runCancellation))
            {
                return 0;
            }

            if (engineExit.IsCompleted)
            {
                await engineExit.ConfigureAwait(false);
                return await EngineExitedAsync(connection, runCancellation, callerCancellationToken).ConfigureAwait(false);
            }

            Task<bool> readTask = snapshots.WaitToReadAsync(runCancellation.Token).AsTask();
            Task completed = await Task.WhenAny(engineExit, connection.EndedTask, readTask).ConfigureAwait(false);
            if (IsStopped(connection, runCancellation))
            {
                return 0;
            }

            if (completed == engineExit)
            {
                await engineExit.ConfigureAwait(false);
                return await EngineExitedAsync(connection, runCancellation, callerCancellationToken).ConfigureAwait(false);
            }

            bool hasData = await readTask.ConfigureAwait(false);
            if (!hasData)
            {
                return 0;
            }

            while (snapshots.TryRead(out CaptionSnapshot? snapshot) && snapshot is not null)
            {
                if (IsStopped(connection, runCancellation))
                {
                    return 0;
                }

                if (engineExit.IsCompleted)
                {
                    await engineExit.ConfigureAwait(false);
                    return await EngineExitedAsync(connection, runCancellation, callerCancellationToken).ConfigureAwait(false);
                }

                var message = new WorkerMessage(
                    "caption",
                    null,
                    snapshot.Text,
                    snapshot.ObservedAtUtc);
                await connection.SendAsync(message, runCancellation.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task<int> EngineExitedAsync(
        WorkerConnection connection,
        CancellationTokenSource runCancellation,
        CancellationToken callerCancellationToken)
    {
        if (IsStopped(connection, runCancellation))
        {
            return 0;
        }

        await TrySendErrorAsync(
            connection,
            EngineClosedMessage,
            runCancellation.Token).ConfigureAwait(false);
        return ResultAfterError(connection, callerCancellationToken);
    }

    private static bool IsStopped(WorkerConnection? connection, CancellationTokenSource? runCancellation) =>
        runCancellation?.IsCancellationRequested == true ||
        connection?.EndedTask.IsCompleted == true;

    private static int ResultAfterError(WorkerConnection connection, CancellationToken cancellationToken) =>
        connection.StopRequested || cancellationToken.IsCancellationRequested ? 0 : 1;

    private static async Task TrySendErrorAsync(
        WorkerConnection connection,
        string message,
        CancellationToken cancellationToken)
    {
        try
        {
            if (connection.EndedTask.IsCompleted || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await connection.SendAsync(
                new WorkerMessage("error", null, message),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The app may already have closed its side. Cleanup still closes
            // our side after stopping the engine.
        }
    }

    private enum WindowWaitResult
    {
        WindowFound,
        Stopped,
        TimedOut,
        EngineExited,
    }

    /// <summary>A connection failure which is a normal worker shutdown.</summary>
    private sealed class ConnectionClosedException : Exception;

    /// <summary>Serializes window visibility calls on a background loop.</summary>
    private sealed class WindowVisibilityController : IDisposable
    {
        private const int MaxRetries = 20;
        private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(2);

        private readonly IEngineWindowControl _control;
        private readonly TimeProvider _time;
        private readonly TimeSpan _pollInterval;
        private readonly object _sync = new();
        private TaskCompletionSource _changed = NewSignal();
        private int? _processId;
        private bool _windowFound;
        private bool? _lastWish;
        private long _wishVersion;
        private bool _cleanupRequested;
        private bool _cleanupCompleted;
        private TaskCompletionSource? _cleanupCompletion;
        private bool _disposed;
        private bool _cleanupTimedOut;

        public WindowVisibilityController(
            IEngineWindowControl control,
            TimeProvider time,
            TimeSpan pollInterval)
        {
            _control = control;
            _time = time;
            _pollInterval = pollInterval;
            _ = Task.Run(LoopAsync);
        }

        public void Start(int processId)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _processId = processId;
                SignalLocked();
            }
        }

        public void WindowFound()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _windowFound = true;
                SignalLocked();
            }
        }

        public void Request(bool hidden)
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _lastWish = hidden;
                _wishVersion++;
                SignalLocked();
            }
        }

        public async Task RestoreHiddenAsync()
        {
            TaskCompletionSource completion;
            bool wait;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _cleanupRequested = true;
                completion = _cleanupCompletion ??= NewSignal();
                bool needsWindowCall = _lastWish == true && _processId is not null && _windowFound;
                wait = !_cleanupCompleted && needsWindowCall;
                if (!wait)
                {
                    CompleteCleanupLocked();
                }

                SignalLocked();
            }

            if (!wait)
            {
                return;
            }

            using CancellationTokenSource timeoutCancellation = new();
            try
            {
                Task timeout = DelayAsync(CleanupTimeout, timeoutCancellation.Token);
                Task completed = await Task.WhenAny(completion.Task, timeout).ConfigureAwait(false);
                if (completed != completion.Task)
                {
                    AbandonCleanup();
                }
                else
                {
                    await completion.Task.ConfigureAwait(false);
                }
            }
            catch
            {
                AbandonCleanup();
            }
            finally
            {
                timeoutCancellation.Cancel();
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _disposed = true;
                SignalLocked();
            }
        }

        private async Task LoopAsync()
        {
            long observedVersion = -1;
            long attemptVersion = -1;
            bool attemptHidden = false;
            bool retryPending = false;
            bool retryDue = false;
            int retryCount = 0;
            bool cleanupObserved = false;
            long cleanupShowVersion = -1;

            try
            {
                while (true)
                {
                    int? processId;
                    bool windowFound;
                    bool? latestWish;
                    long version;
                    bool cleanupRequested;
                    Task changed;
                    bool shouldCall = false;
                    bool callHidden = false;
                    long callVersion = 0;
                    bool waitForRetry = false;

                    lock (_sync)
                    {
                        if (_disposed || _cleanupTimedOut)
                        {
                            return;
                        }

                        processId = _processId;
                        windowFound = _windowFound;
                        latestWish = _lastWish;
                        version = _wishVersion;
                        callVersion = version;
                        cleanupRequested = _cleanupRequested;
                        changed = _changed.Task;

                        if (version != observedVersion)
                        {
                            observedVersion = version;
                            attemptVersion = -1;
                            retryPending = false;
                            retryDue = false;
                            retryCount = 0;
                        }

                        if (cleanupRequested && !cleanupObserved)
                        {
                            cleanupObserved = true;
                            attemptVersion = -1;
                            retryPending = false;
                            retryDue = false;
                            retryCount = 0;
                        }

                        if (cleanupRequested)
                        {
                            if (_cleanupCompleted || processId is null || latestWish != true || !windowFound ||
                                cleanupShowVersion == version)
                            {
                                CompleteCleanupLocked();
                                return;
                            }

                            // Cleanup supersedes any pending retry. One show
                            // attempt is enough before the engine is stopped;
                            // retrying here could unnecessarily delay shutdown.
                            shouldCall = true;
                            callHidden = false;
                        }
                        else if (processId is int && windowFound && latestWish is bool wish)
                        {
                            bool sameAttempt = attemptVersion == version && attemptHidden == wish;
                            if (!sameAttempt || (retryPending && retryDue))
                            {
                                shouldCall = true;
                                callHidden = wish;
                            }
                            else if (retryPending)
                            {
                                waitForRetry = true;
                            }
                        }
                    }

                    if (shouldCall && processId is int callProcessId)
                    {
                        bool result;
                        bool callWasCleanup;
                        lock (_sync)
                        {
                            if (_disposed || _cleanupTimedOut)
                            {
                                CompleteCleanupLocked();
                                return;
                            }

                            callWasCleanup = _cleanupRequested;
                            if (callWasCleanup)
                            {
                                if (_lastWish != true || _processId != callProcessId || !_windowFound)
                                {
                                    CompleteCleanupLocked();
                                    return;
                                }

                                callHidden = false;
                                callVersion = _wishVersion;
                            }
                            else if (version != _wishVersion ||
                                     _processId != callProcessId ||
                                     !_windowFound ||
                                     _lastWish != callHidden)
                            {
                                // A message arrived after the call was planned.
                                continue;
                            }

                        }

                        try
                        {
                            result = _control.SetHidden(callProcessId, callHidden);
                        }
                        catch
                        {
                            // A control failure is just another unsuccessful
                            // attempt and must not terminate the worker.
                            result = false;
                        }

                        lock (_sync)
                        {
                            if (_disposed || _cleanupTimedOut)
                            {
                                CompleteCleanupLocked();
                                return;
                            }

                            if (callWasCleanup)
                            {
                                // A restore is not retried. If another hide
                                // arrived while it was in flight, restore that
                                // newer wish too; otherwise cleanup is complete.
                                cleanupShowVersion = callVersion;
                                if (_lastWish != true || _wishVersion == callVersion)
                                {
                                    CompleteCleanupLocked();
                                    return;
                                }

                                continue;
                            }

                            if (version != _wishVersion)
                            {
                                // A newer wish supersedes the result of this call.
                                continue;
                            }

                            if (cleanupRequested)
                            {
                                if (_lastWish != true)
                                {
                                    CompleteCleanupLocked();
                                    return;
                                }

                                // The cleanup show must follow this in-flight
                                // call; do not mistake a successful hide for
                                // a completed cleanup.
                                continue;
                            }

                            attemptVersion = version;
                            attemptHidden = callHidden;
                            retryDue = false;
                            retryPending = false;
                            if (!result && retryCount < MaxRetries)
                            {
                                retryCount++;
                                retryPending = true;
                            }
                        }

                        continue;
                    }

                    if (waitForRetry)
                    {
                        if (await WaitForRetryAsync(changed).ConfigureAwait(false))
                        {
                            retryDue = true;
                        }

                        continue;
                    }

                    await changed.ConfigureAwait(false);
                }
            }
            catch
            {
                lock (_sync)
                {
                    _disposed = true;
                    CompleteCleanupLocked();
                    SignalLocked();
                }
            }
        }

        private async Task<bool> WaitForRetryAsync(Task changed)
        {
            using CancellationTokenSource delayCancellation = new();
            try
            {
                Task delay = DelayAsync(_pollInterval, delayCancellation.Token);
                Task completed = await Task.WhenAny(changed, delay).ConfigureAwait(false);
                if (completed == changed)
                {
                    delayCancellation.Cancel();
                    try
                    {
                        await delay.ConfigureAwait(false);
                    }
                    catch
                    {
                        // The retry timer was superseded by a newer message.
                    }

                    return false;
                }

                await delay.ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            TaskCompletionSource completion = NewSignal();
            using ITimer timer = _time.CreateTimer(
                _ => completion.TrySetResult(),
                null,
                delay,
                Timeout.InfiniteTimeSpan);
            using CancellationTokenRegistration registration = cancellationToken.Register(
                () => completion.TrySetCanceled(cancellationToken));
            await completion.Task.ConfigureAwait(false);
        }

        private void AbandonCleanup()
        {
            lock (_sync)
            {
                _cleanupTimedOut = true;
                _disposed = true;
                CompleteCleanupLocked();
                SignalLocked();
            }
        }

        private void CompleteCleanupLocked()
        {
            _cleanupCompleted = true;
            _cleanupCompletion?.TrySetResult();
        }

        private void SignalLocked()
        {
            TaskCompletionSource changed = _changed;
            _changed = NewSignal();
            changed.TrySetResult();
        }

        private static TaskCompletionSource NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>One worker socket with a continuous app-message reader.</summary>
    private sealed class WorkerConnection
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly StreamReader _reader;
        private readonly CancellationTokenSource _readCancellation;
        private readonly CancellationTokenSource _runCancellation;
        private readonly WindowVisibilityController _visibility;
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _endedFlag;
        private int _closed;
        private int _stopRequested;

        public WorkerConnection(
            TcpClient client,
            CancellationTokenSource runCancellation,
            WindowVisibilityController visibility)
        {
            _client = client;
            _stream = client.GetStream();
            _reader = new StreamReader(
                _stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                bufferSize: 1024,
                leaveOpen: true);
            _runCancellation = runCancellation;
            _visibility = visibility;
            _readCancellation = CancellationTokenSource.CreateLinkedTokenSource(runCancellation.Token);
        }

        public Task EndedTask => _ended.Task;

        public bool StopRequested => Volatile.Read(ref _stopRequested) != 0;

        public async Task ReadLoopAsync()
        {
            try
            {
                while (true)
                {
                    string? line = await _reader.ReadLineAsync(_readCancellation.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        SignalEnded();
                        return;
                    }

                    WorkerMessage? message = WorkerMessage.Parse(line);
                    if (message is null)
                    {
                        continue;
                    }

                    if (message.Kind == "stop")
                    {
                        Interlocked.Exchange(ref _stopRequested, 1);
                        SignalEnded();
                        return;
                    }

                    if (message.Kind == "hide")
                    {
                        _visibility.Request(true);
                    }
                    else if (message.Kind == "show")
                    {
                        _visibility.Request(false);
                    }
                }
            }
            catch
            {
                // EOF, a reset socket, invalid UTF-8, and cancellation all end
                // the worker in the same way: stop its engine and close.
                SignalEnded();
            }
        }

        public async Task SendAsync(WorkerMessage message, CancellationToken cancellationToken)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonLine());
            try
            {
                await _stream.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException)
            {
                SignalEnded();
                throw new ConnectionClosedException();
            }
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
            {
                return;
            }

            _ended.TrySetResult();
            try
            {
                _readCancellation.Cancel();
            }
            catch
            {
                // The connection may already be closed.
            }

            try
            {
                _reader.Dispose();
            }
            catch
            {
                // The socket may already be closed.
            }

            try
            {
                _client.Close();
            }
            catch
            {
                // The socket may already be closed.
            }

            _readCancellation.Dispose();
        }

        private void SignalEnded()
        {
            if (Interlocked.Exchange(ref _endedFlag, 1) == 0)
            {
                _ended.TrySetResult();
            }

            if (!_runCancellation.IsCancellationRequested)
            {
                try
                {
                    _runCancellation.Cancel();
                }
                catch
                {
                    // The run is already ending; cleanup will finish the rest.
                }
            }
        }
    }
}
