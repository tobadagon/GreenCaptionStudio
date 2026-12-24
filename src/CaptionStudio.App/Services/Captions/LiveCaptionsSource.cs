using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// An <see cref="ICaptionSource"/> that observes the Live Captions window
/// through a <see cref="CaptionPoller"/> on one background loop.
///
/// Read-only: the loop only reads the window; it sends no input to any
/// window and never starts or stops anything. A failing poll, or a failing
/// <see cref="SnapshotObserved"/> subscriber, never ends the loop; the last
/// error message is kept in <see cref="LastError"/>.
/// </summary>
public sealed class LiveCaptionsSource : ICaptionSource
{
    private readonly CaptionPoller _poller;
    private readonly TimeSpan _pollInterval;

    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    /// <summary>
    /// Creates a source that polls the given poller every
    /// <paramref name="pollInterval"/>.
    /// </summary>
    /// <param name="poller">The poller that reads the caption window.</param>
    /// <param name="workerId">The worker whose snapshots this source raises.</param>
    /// <param name="pollInterval">How often to poll; must be positive.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="pollInterval"/> is not positive.
    /// </exception>
    public LiveCaptionsSource(CaptionPoller poller, string workerId, TimeSpan pollInterval)
    {
        if (pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), pollInterval, "The poll interval must be positive.");
        }

        _poller = poller;
        WorkerId = workerId;
        _pollInterval = pollInterval;
    }

    /// <inheritdoc/>
    public string WorkerId { get; }

    /// <inheritdoc/>
    public event EventHandler<CaptionSnapshot>? SnapshotObserved;

    /// <inheritdoc/>
    public event EventHandler<string>? Lost
    {
        add { }
        remove { }
    }

    /// <summary>
    /// The message of the last error raised during a poll cycle — either the
    /// poll itself failed or a <see cref="SnapshotObserved"/> subscriber
    /// threw — or null after a cycle that completed without an error. Kept
    /// for diagnostics; it never ends the loop.
    /// </summary>
    public string? LastError { get; private set; }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">
    /// The source is already started; call <see cref="StopAsync"/> before
    /// starting it again.
    /// </exception>
    /// <remarks>
    /// <paramref name="cancellationToken"/> only stops this loop; call
    /// <see cref="StopAsync"/> (or <see cref="DisposeAsync"/>) to clean up
    /// and allow another start.
    /// </remarks>
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_loop is not null)
        {
            throw new InvalidOperationException("The caption source is already started; stop it before starting it again.");
        }

        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellation = cancellation;
        _loop = Task.Run(() => RunLoopAsync(cancellation.Token));
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A <see cref="SnapshotObserved"/> subscriber must not block on
    /// <see cref="StopAsync"/>: StopAsync waits for the loop to end, and the
    /// loop is what runs the subscriber, so blocking there would deadlock.
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? cancellation = _cancellation;
        Task? loop = _loop;
        if (cancellation is null || loop is null)
        {
            // Not started (or already stopped): nothing to do.
            return;
        }

        _cancellation = null;
        _loop = null;
        cancellation.Cancel();
        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The loop ended because it was cancelled: the expected end.
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    /// <inheritdoc/>
    public Task SetEngineHiddenAsync(bool hidden) => Task.CompletedTask;

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(_pollInterval);
        try
        {
            do
            {
                PollOnce();
            }
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // StopAsync, DisposeAsync or the start token cancelled the loop.
        }
    }

    private void PollOnce()
    {
        try
        {
            CaptionSnapshot? snapshot = _poller.Poll();
            LastError = null; // A good poll clears the previous error.
            if (snapshot is not null)
            {
                SnapshotObserved?.Invoke(this, snapshot);
            }
        }
        catch (Exception exception)
        {
            // One failing poll (or one failing subscriber) must never end the
            // loop: remember the message and keep polling.
            LastError = exception.Message;
        }
    }
}