using System.Threading.Channels;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Takes finished caption segments and translates them in order through an
/// <see cref="ITranslationProvider"/>, one segment per request. A single
/// background worker reads a <see cref="Channel{T}"/>, so requests never
/// overlap and results are raised in the order the segments arrived. Each
/// enqueued segment gives exactly one <see cref="TranslatedSegment"/>, whose
/// Source is the same instance that was enqueued: nothing is joined,
/// skipped or dropped.
///
/// Nothing here is logged: caption text never reaches a log, an error
/// message or a debugger view this class controls.
///
/// Lifecycle: <see cref="Start"/> begins the worker, <see cref="Enqueue"/>
/// adds segments while it runs, <see cref="StopAsync"/> cancels the request
/// in progress, raises nothing afterwards, clears the queue and the context,
/// and a call that arrives while a stop is in progress awaits the same stop;
/// <see cref="Start"/> works again once the stop has completed.
/// <see cref="DisposeAsync"/> does what <see cref="StopAsync"/> does; after
/// it, <see cref="Start"/> throws <see cref="ObjectDisposedException"/> and
/// <see cref="Enqueue"/> returns false. Not connected to the UI yet.
/// </summary>
public sealed class TranslationPipeline : IAsyncDisposable
{
    /// <summary>
    /// The error sentence reported when the provider throws instead of
    /// returning a failed result. It never contains caption text.
    /// </summary>
    private const string ProviderFailedError = "The translation failed.";

    private static readonly TimeSpan PreloadInterval = TimeSpan.FromMinutes(4);

    private enum PipelineState
    {
        /// <summary>Not running; <see cref="Start"/> may begin a run.</summary>
        Stopped,

        /// <summary>Running; segments are accepted and translated.</summary>
        Running,

        /// <summary>
        /// <see cref="StopAsync"/> is cancelling the worker; no new segment
        /// is accepted, <see cref="Start"/> must wait for the stop, and
        /// further stop calls await the same stop task.
        /// </summary>
        Stopping,
    }

    /// <summary>State belonging to one preload worker run.</summary>
    private sealed class PreloadState
    {
        public TaskCompletionSource FirstPreload { get; set; } = NewCompletion();

        public TaskCompletionSource Changed { get; set; } = NewCompletion();

        public static TaskCompletionSource NewCompletion() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Wakes the worker; called only while holding the pipeline sync object.</summary>
        public void Signal()
        {
            Changed.TrySetResult();
            Changed = NewCompletion();
        }
    }

    private readonly ITranslationProvider _provider;
    private readonly TranslationPipelineOptions _options;
    private readonly TimeProvider _time;
    private readonly IPreloadableProvider? _preloadableProvider;
    private readonly object _sync = new();

    // The last successful (source, translation) pairs, oldest first, at most
    // _options.ContextSize of them. Failed exchanges are never added.
    private readonly List<TranslationContextItem> _context = [];

    private PipelineState _state = PipelineState.Stopped;
    private Channel<CaptionSegment>? _queue;
    private CancellationTokenSource? _cancellation;
    private Task? _worker;
    private Task? _preloadWorker;
    private PreloadState? _preload;
    private bool _isPaused;

    // The in-progress stop. A StopAsync/DisposeAsync call that arrives while
    // a stop is running awaits this same task; it is cleared once the stop
    // has completed, so Start works again.
    private Task? _stopping;
    private bool _disposed;

    /// <summary>
    /// Raised once per enqueued segment, in the order the segments arrived,
    /// after its request completes: a success carries the translation, a
    /// failure carries the short error sentence. Events are raised on the
    /// worker's own thread, never on the thread that enqueued the segment,
    /// so a subscriber must not block for long. An exception thrown by a
    /// subscriber is caught and does not end the worker.
    /// </summary>
    public event EventHandler<TranslatedSegment>? SegmentTranslated;

    /// <summary>
    /// Completes when the current preload gate ends, whether it succeeds, fails,
    /// or is cancelled. A run started while paused has an incomplete gate until
    /// a preload ends after resuming, or until the run is stopped. Resuming a
    /// running pipeline replaces it with a new incomplete gate. It is completed
    /// before <see cref="Start"/> and when the provider cannot preload.
    /// </summary>
    public Task FirstPreload
    {
        get
        {
            lock (_sync)
            {
                return _preload?.FirstPreload.Task ?? Task.CompletedTask;
            }
        }
    }

    /// <summary>
    /// Pauses preload attempts without rejecting enqueued segments. The default
    /// is false. Safe to set from any thread, including before <see cref="Start"/>;
    /// the value survives stop and restart. Resuming a running pipeline starts a
    /// preload immediately and replaces <see cref="FirstPreload"/>. Without
    /// preload support this property has no effect.
    /// </summary>
    public bool IsPaused
    {
        get
        {
            lock (_sync)
            {
                return _isPaused;
            }
        }
        set
        {
            lock (_sync)
            {
                if (_isPaused == value)
                {
                    return;
                }

                _isPaused = value;
                if (_preload is not null && _state == PipelineState.Running)
                {
                    if (!value)
                    {
                        // The model may have been unloaded while paused. Only
                        // this new gate may be completed by the next preload.
                        _preload.FirstPreload = PreloadState.NewCompletion();
                    }

                    _preload.Signal();
                }
            }
        }
    }

    /// <summary>
    /// Creates the pipeline. Nothing starts until <see cref="Start"/> is
    /// called.
    /// </summary>
    /// <param name="provider">The backend that translates each segment.</param>
    /// <param name="options">Languages and context size for every request.</param>
    /// <param name="time">The clock used for preload delays; null uses the system clock.</param>
    public TranslationPipeline(
        ITranslationProvider provider,
        TranslationPipelineOptions options,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);
        _provider = provider;
        _options = options;
        _time = time ?? TimeProvider.System;
        _preloadableProvider = provider as IPreloadableProvider;
    }

    /// <summary>
    /// Starts the background worker. Segments enqueued afterwards are
    /// translated in order.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The pipeline was disposed with <see cref="DisposeAsync"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The pipeline is already running or stopping.
    /// </exception>
    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_state != PipelineState.Stopped)
            {
                throw new InvalidOperationException("The translation pipeline is already running.");
            }

            CancellationTokenSource cancellation = new();
            Channel<CaptionSegment> queue = Channel.CreateUnbounded<CaptionSegment>();
            PreloadState? preload = _preloadableProvider is null ? null : new PreloadState();
            _preload = preload;
            _cancellation = cancellation;
            _queue = queue;
            _state = PipelineState.Running;
            if (preload is not null)
            {
                _preloadWorker = Task.Run(() => RunPreloadWorkerAsync(
                    _preloadableProvider!,
                    cancellation.Token,
                    preload));
            }

            _worker = Task.Run(() => RunWorkerAsync(queue, cancellation.Token, preload));
        }
    }

    /// <summary>
    /// Queues one finished segment for translation. Returns false when the
    /// pipeline is not running (before <see cref="Start"/>, while stopping,
    /// after <see cref="StopAsync"/> or after <see cref="DisposeAsync"/>);
    /// the segment is then not queued anywhere.
    /// </summary>
    /// <param name="segment">The finished segment; queued as-is.</param>
    /// <returns>True when the segment was queued; false when not running.</returns>
    public bool Enqueue(CaptionSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        lock (_sync)
        {
            if (_disposed || _state != PipelineState.Running || _queue is null)
            {
                return false;
            }

            return _queue.Writer.TryWrite(segment);
        }
    }

    /// <summary>
    /// Stops the pipeline: cancels the request in progress (the provider
    /// ends it through its cancellation token), raises nothing afterwards,
    /// clears the queue and the context, and waits for the worker to end.
    /// A call that arrives while a stop is already in progress awaits the
    /// same stop instead of returning early. <see cref="Start"/> works
    /// again once the stop has completed.
    /// </summary>
    /// <returns>A task that completes when the worker has ended.</returns>
    public async Task StopAsync()
    {
        Task stopping;
        lock (_sync)
        {
            // A paused run has no preload that could complete this gate. Stop
            // must release it even when the provider ignores cancellation.
            _preload?.FirstPreload.TrySetResult();
            switch (_state)
            {
                case PipelineState.Stopped:
                    // Never started, or already stopped.
                    return;
                case PipelineState.Stopping:
                    // A stop is already in progress: await the same one.
                    stopping = _stopping!;
                    break;
                default: // Running
                    _state = PipelineState.Stopping;
                    stopping = StopCoreAsync();
                    if (_state == PipelineState.Stopping)
                    {
                        // The stop is still running: share it with later
                        // callers. If it completed synchronously the state
                        // is already Stopped and there is nothing to share.
                        _stopping = stopping;
                    }

                    break;
            }
        }

        await stopping.ConfigureAwait(false);
    }

    /// <summary>
    /// Cancels the worker, clears the queue, waits for the worker to end
    /// and then resets the pipeline so <see cref="Start"/> works again.
    /// </summary>
    private async Task StopCoreAsync()
    {
        Task? worker;
        Task? preloadWorker;
        CancellationTokenSource? cancellation;
        Channel<CaptionSegment>? queue;
        PreloadState? preload;

        lock (_sync)
        {
            worker = _worker;
            preloadWorker = _preloadWorker;
            cancellation = _cancellation;
            queue = _queue;
            preload = _preload;
        }

        try
        {
            // Cancel first: the worker's current request ends through the
            // token and nothing is raised afterwards.
            cancellation?.Cancel();

            // Clear the queue: nothing that waits is translated.
            if (queue is not null)
            {
                while (queue.Reader.TryRead(out _))
                {
                }
            }

            if (worker is not null && preloadWorker is not null)
            {
                await Task.WhenAll(worker, preloadWorker).ConfigureAwait(false);
            }
            else if (worker is not null)
            {
                await worker.ConfigureAwait(false);
            }
            else if (preloadWorker is not null)
            {
                await preloadWorker.ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_sync)
            {
                _cancellation?.Dispose();
                _cancellation = null;
                _queue = null;
                _worker = null;
                _preloadWorker = null;
                _stopping = null;
                _state = PipelineState.Stopped;
                preload?.FirstPreload.TrySetResult();

                // Clear the context too: the next run starts fresh.
                _context.Clear();
            }
        }
    }

    /// <summary>
    /// Does what <see cref="StopAsync"/> does and marks the pipeline
    /// disposed: afterwards <see cref="Start"/> throws
    /// <see cref="ObjectDisposedException"/> and <see cref="Enqueue"/>
    /// returns false.
    /// </summary>
    /// <returns>A task that completes when the worker has ended.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The worker loop: reads segments one at a time, translates each with
    /// the current context and raises the result. Before every segment it waits
    /// for the current preload gate when the provider supports preloading. The
    /// gate is normally already complete; resume replaces it so the next
    /// segment waits for the new attempt. Ends quietly when the cancellation
    /// token is cancelled (<see cref="StopAsync"/> or <see cref="DisposeAsync"/>).
    /// </summary>
    private async Task RunWorkerAsync(
        Channel<CaptionSegment> queue,
        CancellationToken cancellationToken,
        PreloadState? preload)
    {
        try
        {
            await foreach (CaptionSegment segment in queue.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await WaitForCurrentPreloadAsync(preload, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                TranslatedSegment translated = await TranslateSegmentAsync(segment, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    // Stopped while this segment was being translated:
                    // raise nothing afterwards.
                    return;
                }

                RaiseSegmentTranslated(translated);
            }
        }
        catch (OperationCanceledException)
        {
            // The expected end after StopAsync or DisposeAsync.
        }
    }

    /// <summary>
    /// Waits for the current preload gate. Resuming replaces that gate without
    /// completing the old one, so a wait also listens for the state-change
    /// signal and starts again with the replacement task.
    /// </summary>
    private async Task WaitForCurrentPreloadAsync(
        PreloadState? preload,
        CancellationToken cancellationToken)
    {
        if (preload is null)
        {
            return;
        }

        while (true)
        {
            Task current;
            Task changed;
            lock (_sync)
            {
                current = preload.FirstPreload.Task;
                changed = preload.Changed.Task;
                if (current.IsCompleted)
                {
                    return;
                }
            }

            // A resume signals Changed and installs a new FirstPreload. An
            // older attempt may instead complete its own captured gate; either
            // way, re-read the current gate before translating.
            await Task.WhenAny(current, changed).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs preload attempts independently of translation. An attempt completes
    /// the gate that was current when it started, however it ends. Later
    /// attempts are separated by four minutes on <see cref="TimeProvider"/>,
    /// except that resuming starts one immediately. While paused the worker
    /// waits for a state change instead of starting an attempt. All provider
    /// failures are contained here so they cannot end translation or escape
    /// into <see cref="StopAsync"/>.
    /// </summary>
    private async Task RunPreloadWorkerAsync(
        IPreloadableProvider provider,
        CancellationToken cancellationToken,
        PreloadState state)
    {
        // A provider may ignore cancellation. Release the public gate as soon
        // as this run is cancelled, without changing StopAsync's wait for the
        // provider itself. Reading the current gate also covers a resume that
        // replaced it while an older attempt was running.
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            lock (_sync)
            {
                state.FirstPreload.TrySetResult();
            }
        });

        bool preloadDue = true;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Task changed;
                bool paused;
                TaskCompletionSource? attempt = null;
                lock (_sync)
                {
                    paused = _isPaused;
                    changed = state.Changed.Task;
                    if (!paused && (preloadDue || !state.FirstPreload.Task.IsCompleted))
                    {
                        // Capture the gate with the attempt. If resume replaces
                        // it while this provider call is running, this attempt
                        // cannot complete the replacement.
                        attempt = state.FirstPreload;
                        preloadDue = false;
                    }
                }

                if (paused)
                {
                    await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (attempt is not null)
                {
                    try
                    {
                        await provider.PreloadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        // A preload is best-effort. In particular, a server that
                        // does not implement the endpoint must not stop translation.
                    }
                    finally
                    {
                        attempt.TrySetResult();
                    }

                    continue;
                }

                if (await WaitForPreloadDelayAsync(changed, cancellationToken).ConfigureAwait(false))
                {
                    preloadDue = true;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // StopAsync or DisposeAsync cancelled the preload or its delay.
        }
        catch (Exception)
        {
            // No preload failure may escape the background worker.
        }
        finally
        {
            // Also release a segment waiting on the current gate if the worker
            // ends because of cancellation or an unexpected failure.
            lock (_sync)
            {
                state.FirstPreload.TrySetResult();
            }
        }
    }

    /// <summary>Waits for the repeat interval or a pause/resume signal.</summary>
    private async Task<bool> WaitForPreloadDelayAsync(
        Task changed,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource delayCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task delay = Task.Delay(PreloadInterval, _time, delayCancellation.Token);
        Task winner = await Task.WhenAny(delay, changed).ConfigureAwait(false);
        if (winner == delay)
        {
            await delay.ConfigureAwait(false);
            return true;
        }

        delayCancellation.Cancel();
        try
        {
            await delay.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The state change won; the abandoned repeat timer is cancelled.
        }

        return false;
    }

    /// <summary>
    /// Translates one segment with one request. A failed result becomes a
    /// <see cref="TranslatedSegment"/> with the error set; an exception
    /// from the provider becomes the error
    /// <c>"The translation failed."</c> and does not end the worker —
    /// including an <see cref="OperationCanceledException"/> the provider
    /// raised for its own reason, such as an HTTP timeout. Only the
    /// cancellation caused by <see cref="StopAsync"/> (or
    /// <see cref="DisposeAsync"/>) propagates, ending the worker quietly.
    /// </summary>
    private async Task<TranslatedSegment> TranslateSegmentAsync(CaptionSegment segment, CancellationToken cancellationToken)
    {
        TranslationRequest request = new(
            segment.Text,
            _options.SourceLanguage,
            _options.TargetLanguage,
            SnapshotContext());

        TranslationResult result;
        try
        {
            result = await _provider.TranslateAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // StopAsync (or DisposeAsync) cancelled this request: end the
            // worker quietly.
            throw;
        }
        catch (Exception)
        {
            // Any other failure becomes the generic error; the worker
            // continues with the next segment.
            result = TranslationResult.Fail(ProviderFailedError);
        }

        if (result.IsSuccess)
        {
            string translation = result.Text ?? string.Empty;
            AddToContext(segment.Text, translation);
            return new TranslatedSegment(segment, translation, null);
        }

        return new TranslatedSegment(segment, null, result.Error);
    }

    /// <summary>
    /// Invokes the subscribers, swallowing any exception a subscriber
    /// throws so it never ends the worker. Nothing is logged.
    /// </summary>
    private void RaiseSegmentTranslated(TranslatedSegment translated)
    {
        try
        {
            SegmentTranslated?.Invoke(this, translated);
        }
        catch (Exception)
        {
            // A subscriber's exception must not end the worker.
        }
    }

    /// <summary>
    /// A copy of the current context, oldest first, for the next request.
    /// </summary>
    private TranslationContextItem[] SnapshotContext()
    {
        lock (_sync)
        {
            return _context.ToArray();
        }
    }

    /// <summary>
    /// Records one successful exchange and trims the list to the last
    /// <see cref="TranslationPipelineOptions.ContextSize"/> pairs. Failed
    /// exchanges are never recorded.
    /// </summary>
    private void AddToContext(string source, string translation)
    {
        lock (_sync)
        {
            _context.Add(new TranslationContextItem(source, translation));
            int keep = Math.Max(0, _options.ContextSize);
            while (_context.Count > keep)
            {
                _context.RemoveAt(0);
            }
        }
    }
}