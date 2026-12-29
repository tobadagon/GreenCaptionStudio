using System.Threading.Channels;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// The pending-caption event payload: the language that is speaking (null
/// when nothing is pending) and the text seen so far.
/// </summary>
/// <param name="Language">The speaking language; null when nothing is pending.</param>
/// <param name="Text">The text seen so far; empty when nothing is pending.</param>
public sealed record PendingCaption(SpokenLanguage? Language, string Text);

/// <summary>
/// A translation of the pending, unfinished caption.
/// </summary>
/// <param name="Language">The language of the pending caption.</param>
/// <param name="Translation">The translated pending text.</param>
public sealed record PendingTranslation(SpokenLanguage Language, string Translation);

/// <summary>
/// One live session: two caption sources, the <see cref="ConversationTracker"/>
/// that turns their snapshots into accepted sentences, and one
/// <see cref="TranslationPipeline"/> per direction. The session owns and
/// disposes the sources and the pipelines; it starts and stops no process.
///
/// Threading: source handlers only enqueue into one unbounded single-reader
/// channel; one worker is the only code that touches the tracker and raises
/// every event, except the final empty <see cref="PendingChanged"/> that
/// <see cref="StopAsync"/> raises after the worker has ended. One semaphore
/// serializes start and stop. <see cref="Mode"/> and
/// <see cref="TranslationEnabled"/> have volatile semantics and are safe to set
/// from any thread at any time.
///
/// Lifecycle: <see cref="StartAsync"/>, then any number of
/// <see cref="StopAsync"/>/restart cycles; <see cref="DisposeAsync"/> at the end.
/// </summary>
public sealed class CaptionSession : ICaptionSession
{
    private readonly ICaptionSource _english;
    private readonly ICaptionSource _spanish;
    private readonly TranslationPipeline _englishToSpanish;
    private readonly TranslationPipeline _spanishToEnglish;
    private readonly PreviewTranslator? _englishPreview;
    private readonly PreviewTranslator? _spanishPreview;
    private readonly ConversationTracker _tracker;
    private readonly TimeProvider _time;
    private readonly object _sync = new();

    // State belonging to one start/stop run. The mutable fields are guarded by
    // _sync; SourceLost captures this run so a late event cannot affect a new one.
    private sealed class RunState
    {
        public RunState(Action<RunState, string> onLost)
        {
            SourceLost = (_, text) => onLost(this, text);
        }

        public EventHandler<string> SourceLost { get; }

        public bool Starting = true;
        public bool StopBegun;
        public bool LostSeen;
        public bool FailedReported;
        public string? StartLoss;
        public TaskCompletionSource StartLossSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private RunState? _run;

    // Serializes start and stop: a stop during a start waits for the start,
    // then stops. Two stops at once share one stop.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Unbounded, single reader: a fast engine can never make the queue drop
    // captions or translations. Recreated on every start.
    private Channel<SessionItem>? _queue;
    private Task? _worker;

    // Guarded by _sync: 1 while the session runs, 0 when stopped or never started.
    private int _running;

    // The shared stop of the current run, so a second StopAsync joins the
    // first instead of starting a parallel one. Guarded by _sync. Cleared by
    // the next StartAsync, never by the stop itself: nulling it before the
    // store below would make every later stop return the old task and stop nothing.
    private Task? _stopTask;

    // Volatile-backed LanguageMode storage: C# has no volatile enums.
    private int _mode;

    private volatile bool _translationEnabled = true;

    // The last value applied by the session worker. The public value may change
    // between items; the worker applies it at the next item or tick.
    private bool _appliedTranslationEnabled = true;

    private bool _disposed;

    // Fixed snapshot handlers: the same delegate instances are added on start
    // and removed on stop. Each run has its own loss handler.
    private readonly EventHandler<CaptionSnapshot> _englishSnapshot;
    private readonly EventHandler<CaptionSnapshot> _spanishSnapshot;

    // The pending state last raised through PendingChanged, so the event is
    // raised only when the language or the text changed. Touched by the
    // worker and by the thread that stopped the session (after the worker ended).
    private (SpokenLanguage? Language, string Text) _lastPending = (null, string.Empty);

    // Identifies the preview request generation. Only the worker touches it;
    // preview callbacks merely enqueue the number supplied by Update.
    private long _previewSentence;

    public CaptionSession(
        ICaptionSource english,
        ICaptionSource spanish,
        TranslationPipeline englishToSpanish,
        TranslationPipeline spanishToEnglish,
        ConversationTracker tracker,
        TimeProvider time,
        TimeSpan tickInterval,
        PreviewTranslator? englishPreview = null,
        PreviewTranslator? spanishPreview = null)
    {
        ArgumentNullException.ThrowIfNull(english);
        ArgumentNullException.ThrowIfNull(spanish);
        ArgumentNullException.ThrowIfNull(englishToSpanish);
        ArgumentNullException.ThrowIfNull(spanishToEnglish);
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentNullException.ThrowIfNull(time);
        if (tickInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickInterval), tickInterval, "The tick interval must be positive.");
        }

        _english = english;
        _spanish = spanish;
        _englishToSpanish = englishToSpanish;
        _spanishToEnglish = spanishToEnglish;
        _englishPreview = englishPreview;
        _spanishPreview = spanishPreview;
        _tracker = tracker;
        _time = time;
        TickInterval = tickInterval;

        _englishSnapshot = (_, snapshot) => _queue?.Writer.TryWrite(new SessionItem(snapshot, SpokenLanguage.English));
        _spanishSnapshot = (_, snapshot) => _queue?.Writer.TryWrite(new SessionItem(snapshot, SpokenLanguage.Spanish));
    }

    /// <summary>The tracker tick period. Fixed at construction; must be positive.</summary>
    public TimeSpan TickInterval { get; }

    /// <summary>
    /// The language the pending caption prefers. Safe to set from any thread
    /// at any time, including during a running session. The worker applies it
    /// to the tracker before each tracker call.
    /// </summary>
    public LanguageMode Mode
    {
        get => (LanguageMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    /// <summary>
    /// Whether new accepted sentences are sent to translation pipelines and
    /// pending captions are sent to previews. The default is true. Safe to set
    /// from any thread, including before <see cref="StartAsync"/>; the worker
    /// applies a change at its next item or tick.
    /// </summary>
    public bool TranslationEnabled
    {
        get => _translationEnabled;
        set => _translationEnabled = value;
    }

    /// <summary>
    /// Raised when the tracker completes a sentence. The segment is also sent
    /// to the pipeline for its direction; <see cref="SentenceTranslated"/> for
    /// it comes later.
    /// </summary>
    public event EventHandler<AcceptedSentence>? SentenceAccepted;

    /// <summary>
    /// Raised when a translation of an accepted sentence arrives. The segment
    /// is the one that was accepted; the translation is the pipeline's result.
    /// </summary>
    public event EventHandler<TranslatedSegment>? SentenceTranslated;

    /// <summary>
    /// Raised when the pending (unfinished) caption changes, only when the
    /// language or the text differs from the last raise. After
    /// <see cref="StopAsync"/>, if something was pending, one final
    /// (null, "") is raised.
    /// </summary>
    public event EventHandler<PendingCaption>? PendingChanged;

    /// <summary>
    /// Raised when a translation arrives for the current pending caption. Late
    /// answers for an accepted sentence or another language are discarded.
    /// </summary>
    public event EventHandler<PendingTranslation>? PendingTranslated;

    /// <summary>
    /// Raised once when the worker ends with an exception, for example when
    /// the tracker throws. Subscribers that throw are ignored.
    /// </summary>
    public event EventHandler<Exception>? Failed;

    /// <summary>
    /// Starts the session: the tracker, both pipelines, the worker, the source
    /// subscriptions, and then the sources themselves. Calling it twice throws
    /// <see cref="InvalidOperationException"/>; starting after disposal throws
    /// <see cref="ObjectDisposedException"/>. A stop that begins during this
    /// start waits for it, then stops. If a source fails to start, everything
    /// that was started is stopped and the exception is rethrown; the cleanup
    /// runs without the gate so it cannot deadlock on it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The session is already running.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_running == 1)
            {
                throw new InvalidOperationException("The caption session is already running.");
            }

            // A fresh run: the previous stop task and all loss/failure state
            // are no longer shared with this run.
            RunState run = new(OnSourceLost);
            lock (_sync)
            {
                _stopTask = null;
                _running = 1;
                _run = run;
            }

            _queue = Channel.CreateUnbounded<SessionItem>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });

            bool translationEnabled = TranslationEnabled;
            _appliedTranslationEnabled = translationEnabled;
            _englishToSpanish.IsPaused = !translationEnabled;
            _spanishToEnglish.IsPaused = !translationEnabled;

            DateTime now = _time.GetUtcNow().UtcDateTime;
            _tracker.Start(now);
            if (!translationEnabled)
            {
                // Do not let an answer from an earlier run become current when
                // this run starts with translation disabled.
                _previewSentence++;
                _englishPreview?.Clear();
                _spanishPreview?.Clear();
            }

            _englishToSpanish.Start();
            _spanishToEnglish.Start();
            _englishPreview?.WaitFor(_englishToSpanish.FirstPreload);
            _spanishPreview?.WaitFor(_spanishToEnglish.FirstPreload);

            _english.SnapshotObserved += _englishSnapshot;
            _spanish.SnapshotObserved += _spanishSnapshot;
            _english.Lost += run.SourceLost;
            _spanish.Lost += run.SourceLost;

            _englishToSpanish.SegmentTranslated += OnPipelineTranslated;
            _spanishToEnglish.SegmentTranslated += OnPipelineTranslated;

            if (_englishPreview is not null)
            {
                _englishPreview.Translated += OnPreviewTranslated;
            }

            if (_spanishPreview is not null)
            {
                _spanishPreview.Translated += OnPreviewTranslated;
            }

            _worker = Task.Run(() => RunWorkerAsync(run));

            // Start the sources last: a failure or a loss here stops everything
            // started above and rethrows the start failure.
            try
            {
                await StartSourceAsync(_english, run).ConfigureAwait(false);
                await StartSourceAsync(_spanish, run).ConfigureAwait(false);
                CompleteStart(run);
            }
            catch
            {
                string? lostText;
                lock (_sync)
                {
                    lostText = run.StartLoss;
                    run.Starting = false;
                    run.StopBegun = true;
                    _running = 0;
                }

                try
                {
                    await StopCoreAsync(run).ConfigureAwait(false);
                }
                catch
                {
                    // The start failure is the exception the caller must see.
                }

                if (lostText is not null)
                {
                    throw new InvalidOperationException(lostText);
                }

                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // A source can raise Lost while its StartAsync is still waiting. In that
    // case do not leave StartAsync stuck behind a source that has already ended.
    private async Task StartSourceAsync(ICaptionSource source, RunState run)
    {
        Task start = source.StartAsync();
        Task loss = run.StartLossSignal.Task;
        Task winner = await Task.WhenAny(start, loss).ConfigureAwait(false);
        if (winner == loss)
        {
            // The source's start may still complete later. Observe it so a
            // late failure cannot become an unobserved task exception.
            _ = ObserveSourceStartAsync(start);
            throw new InvalidOperationException(run.StartLoss!);
        }

        await start.ConfigureAwait(false);

        string? lostText;
        lock (_sync)
        {
            lostText = run.StartLoss;
        }

        if (lostText is not null)
        {
            throw new InvalidOperationException(lostText);
        }
    }

    private static async Task ObserveSourceStartAsync(Task start)
    {
        try
        {
            await start.ConfigureAwait(false);
        }
        catch
        {
            // The start failure is already being handled by StartAsync.
        }
    }

    private void CompleteStart(RunState run)
    {
        lock (_sync)
        {
            if (run.StartLoss is not null)
            {
                throw new InvalidOperationException(run.StartLoss);
            }

            run.Starting = false;
        }
    }

    /// <summary>
    /// Stops the session: the sources stop first (no new snapshots), the
    /// subscriptions go, the worker drains what is already queued and then
    /// ends, the pipelines stop, and a final empty <see cref="PendingChanged"/>
    /// clears whatever was pending. Every step runs even when a source or a
    /// pipeline throws; the first such exception is rethrown at the end. A
    /// concurrent second caller waits for the same stop. Stopping a stopped
    /// session does nothing.
    /// </summary>
    public Task StopAsync()
    {
        // Only the two fields are read under the lock; the stop itself never
        // runs inside it, so no event is ever raised under the lock.
        lock (_sync)
        {
            if (_stopTask is not null)
            {
                return _stopTask; // this run's stop: running or done, join it
            }

            if (_running == 0)
            {
                return Task.CompletedTask; // stopped or never started
            }

            // From this point on, a source loss belongs to a session that is
            // already stopping and must not raise Failed.
            if (_run is not null)
            {
                _run.StopBegun = true;
            }
        }

        return StopSlowAsync();
    }

    /// <summary>
    /// Shows or hides both engines' caption windows. Both sources are attempted
    /// even when one fails, and failures are ignored so the session is unaffected.
    /// </summary>
    public async Task SetEngineHiddenAsync(bool hidden)
    {
        try
        {
            await _english.SetEngineHiddenAsync(hidden).ConfigureAwait(false);
        }
        catch
        {
            // The Spanish source must still receive the request.
        }

        try
        {
            await _spanish.SetEngineHiddenAsync(hidden).ConfigureAwait(false);
        }
        catch
        {
            // Visibility changes are best-effort and never fail the session.
        }
    }

    private async Task StopSlowAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task? inFlight;
            lock (_sync)
            {
                inFlight = _stopTask;
            }

            if (inFlight is not null)
            {
                await inFlight.ConfigureAwait(false); // a stop began while we waited
                return;
            }

            RunState? run;
            bool running;
            lock (_sync)
            {
                run = _run;
                running = _running == 1;
                if (running)
                {
                    _running = 0;
                }
            }

            if (!running)
            {
                return; // a failed start already cleaned everything up
            }

            // Created and stored before anything can observe it, and never
            // nulled by the stop itself: the next StartAsync clears it.
            Task stop = StopCoreAsync(run!);
            lock (_sync)
            {
                _stopTask = stop;
            }

            await stop.ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // The stop core: every step runs even when one throws; the first source
    // or pipeline exception is rethrown at the end. The worker's own exception
    // is reported by Failed, never rethrown here.
    private async Task StopCoreAsync(RunState run)
    {
        Exception? first = null;

        // 1. Stop the sources and unsubscribe: no new snapshots arrive.
        try
        {
            await _english.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }
        finally
        {
            _english.SnapshotObserved -= _englishSnapshot;
            _english.Lost -= run.SourceLost;
        }

        try
        {
            await _spanish.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }
        finally
        {
            _spanish.SnapshotObserved -= _spanishSnapshot;
            _spanish.Lost -= run.SourceLost;
        }

        // 2. Detach the previews and clear both before waiting for the worker.
        // Once detached, a late preview answer cannot enqueue another event.
        if (_englishPreview is not null)
        {
            _englishPreview.Translated -= OnPreviewTranslated;
        }

        if (_spanishPreview is not null)
        {
            _spanishPreview.Translated -= OnPreviewTranslated;
        }

        _englishPreview?.Clear();
        _spanishPreview?.Clear();

        // 3. Let the worker drain everything already queued, then end it.
        _queue?.Writer.TryComplete();
        Task? worker = _worker;
        if (worker is not null)
        {
            try
            {
                await worker.ConfigureAwait(false);
            }
            catch
            {
                // The worker's exception was reported by Failed only.
            }
        }

        // 3. Unsubscribe from the pipelines before stopping them, so a later
        //    start subscribes exactly once.
        _englishToSpanish.SegmentTranslated -= OnPipelineTranslated;
        _spanishToEnglish.SegmentTranslated -= OnPipelineTranslated;

        // 4. Stop the pipelines: in-flight translations are cancelled.
        try
        {
            await _englishToSpanish.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        try
        {
            await _spanishToEnglish.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        // 5. Clear a pending caption if one was shown. The worker has ended,
        //    so this runs on the stopping caller's thread.
        if (_lastPending.Text.Length > 0)
        {
            _lastPending = (null, string.Empty);
            SafeInvoke(PendingChanged, this, new PendingCaption(null, string.Empty));
        }

        if (first is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }

    /// <summary>
    /// Stops the session and disposes the pipelines and the sources. Every
    /// step runs even when one throws; the first exception is rethrown at the
    /// end. Safe to call more than once, and on a session that never started.
    /// Starting after disposal throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Exception? first = null;

        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        _englishToSpanish.SegmentTranslated -= OnPipelineTranslated;
        _spanishToEnglish.SegmentTranslated -= OnPipelineTranslated;

        if (_englishPreview is not null)
        {
            _englishPreview.Translated -= OnPreviewTranslated;
        }

        if (_spanishPreview is not null)
        {
            _spanishPreview.Translated -= OnPreviewTranslated;
        }

        try
        {
            await _englishToSpanish.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        try
        {
            await _spanishToEnglish.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        if (_englishPreview is not null)
        {
            try
            {
                await _englishPreview.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                first ??= ex;
            }
        }

        if (_spanishPreview is not null)
        {
            try
            {
                await _spanishPreview.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                first ??= ex;
            }
        }

        try
        {
            await _english.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        try
        {
            await _spanish.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }

        if (first is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }

    // A source loss is recorded synchronously, but Failed is raised on another
    // thread. In particular, a Failed subscriber may wait for StopAsync or
    // DisposeAsync without blocking the source thread that raised Lost.
    private void OnSourceLost(RunState run, string text)
    {
        bool signalStartLoss = false;
        bool raiseFailed = false;

        lock (_sync)
        {
            if (!ReferenceEquals(_run, run) || run.StopBegun || run.LostSeen || run.FailedReported)
            {
                return;
            }

            run.LostSeen = true;
            if (run.Starting)
            {
                run.StartLoss = text;
                signalStartLoss = true;
            }
            else
            {
                // Reserve the one failure notification now, so a second loss
                // or a worker failure cannot raise Failed again for this run.
                run.FailedReported = true;
                raiseFailed = true;
            }
        }

        if (signalStartLoss)
        {
            run.StartLossSignal.TrySetResult();
            return;
        }

        if (raiseFailed)
        {
            InvalidOperationException failure = new(text);
            _ = Task.Run(() =>
            {
                // Do not deliver a queued notification from an older run into
                // a newly started run.
                lock (_sync)
                {
                    if (!ReferenceEquals(_run, run))
                    {
                        return;
                    }
                }

                SafeInvoke(Failed, this, failure);
            });
        }
    }

    private void ReportWorkerFailure(RunState run, Exception exception)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_run, run) || run.FailedReported || run.LostSeen)
            {
                return;
            }

            run.FailedReported = true;
        }

        SafeInvoke(Failed, this, exception);
    }

    // ---------------------------------------------------------------------
    // The worker
    // ---------------------------------------------------------------------

    // What the worker processes: a snapshot from a source (tagged with its
    // language) or a translation that arrived from a pipeline.
    private readonly record struct SessionItem(
        CaptionSnapshot? Snapshot,
        SpokenLanguage Language,
        TranslatedSegment? Translated = null,
        PreviewTranslation? Preview = null);

    private async Task RunWorkerAsync(RunState run)
    {
        Channel<SessionItem> queue = _queue!;
        TimeSpan tickInterval = TickInterval;

        // The same delay task is kept until its tick is due, and the same
        // WaitToReadAsync task until it completes: a stream of items can no
        // longer starve the tick, and a tick can no longer discard a pending
        // read. No cancellation token: only StopAsync ends the worker, by
        // completing the channel.
        Task<bool>? readTask = null;
        Task? tickTask = null;

        try
        {
            while (true)
            {
                readTask ??= queue.Reader.WaitToReadAsync().AsTask();
                tickTask ??= Task.Delay(tickInterval);

                Task winner = await Task.WhenAny(readTask, tickTask).ConfigureAwait(false);

                // A due tick wins even when the read task happens to be
                // complete as well: a flood of items must never starve it.
                if (winner == tickTask || tickTask.IsCompleted)
                {
                    // Let the tracker complete anything whose time has come,
                    // even with no snapshot in between. The next tick starts
                    // counting from now; the read task is kept either way.
                    tickTask = null;
                    ProcessTick();
                    continue;
                }

                if (!await readTask.ConfigureAwait(false))
                {
                    break; // the channel is completed and drained
                }

                readTask = null; // consumed: wait again next round
                while (queue.Reader.TryRead(out SessionItem item))
                {
                    ProcessItem(item);
                }
            }
        }
        catch (Exception ex)
        {
            // The worker ended with an exception: report it once, through
            // Failed. StopAsync never sees or rethrows it. A source loss that
            // was recorded first owns the single notification for this run.
            ReportWorkerFailure(run, ex);
        }
    }

    private void ProcessItem(SessionItem item)
    {
        // Apply before every item, including a late preview answer, so switching
        // off invalidates that answer before it can raise PendingTranslated.
        bool translationEnabled = ApplyTranslationSetting();
        if (item.Preview is not null)
        {
            // Preview answers are delivered only while their generation and
            // language still describe the pending caption.
            if (item.Preview.Sentence == _previewSentence &&
                _lastPending.Language == item.Language)
            {
                SafeInvoke(PendingTranslated, this,
                    new PendingTranslation(item.Language, item.Preview.Translation));
            }

            return;
        }

        if (item.Translated is not null)
        {
            // A translation arrived: raise it (worker thread), nothing else.
            SafeInvoke(SentenceTranslated, this, item.Translated);
            return;
        }

        if (item.Snapshot is null)
        {
            return;
        }

        _tracker.Mode = Mode;
        HandleUpdate(_tracker.Process(item.Language, item.Snapshot), translationEnabled);
    }

    private void ProcessTick()
    {
        bool translationEnabled = ApplyTranslationSetting();
        _tracker.Mode = Mode;
        HandleUpdate(_tracker.Tick(_time.GetUtcNow().UtcDateTime), translationEnabled);
    }

    /// <summary>Applies a pending TranslationEnabled change on the worker.</summary>
    private bool ApplyTranslationSetting()
    {
        bool enabled = TranslationEnabled;
        if (enabled == _appliedTranslationEnabled)
        {
            return enabled;
        }

        _appliedTranslationEnabled = enabled;
        if (!enabled)
        {
            _englishToSpanish.IsPaused = true;
            _spanishToEnglish.IsPaused = true;
            _previewSentence++;
            _englishPreview?.Clear();
            _spanishPreview?.Clear();
            return false;
        }

        _englishToSpanish.IsPaused = false;
        _spanishToEnglish.IsPaused = false;
        _englishPreview?.WaitFor(_englishToSpanish.FirstPreload);
        _spanishPreview?.WaitFor(_spanishToEnglish.FirstPreload);
        _previewSentence++;

        // RaisePending deduplicates unchanged text. Resuming is different: the
        // current pending text must be offered to its preview again.
        SpokenLanguage? language = _lastPending.Language;
        string text = _lastPending.Text;
        if (language is not null && text.Length > 0)
        {
            UpdatePreview(language.Value, text);
        }

        return true;
    }

    // The one shared handling of a tracker update: raise each accepted
    // sentence, send its segment to the pipeline for its direction when
    // translation is enabled, then raise the pending change. Used by both the
    // snapshot and the tick path.
    private void HandleUpdate(ConversationUpdate update, bool translationEnabled)
    {
        // Read the setting once for the whole update so every accepted sentence
        // agrees with the enqueue decision below.
        bool sentenceAccepted = false;
        foreach (AcceptedSentence accepted in update.Accepted)
        {
            AcceptedSentence sentence = translationEnabled
                ? accepted
                : accepted with { WillTranslate = false };
            _previewSentence++;
            sentenceAccepted = true;

            // The event goes out FIRST, then the same segment to the pipeline.
            SafeInvoke(SentenceAccepted, this, sentence);
            if (translationEnabled)
            {
                TranslationPipeline pipeline = sentence.Language == SpokenLanguage.English
                    ? _englishToSpanish
                    : _spanishToEnglish;
                pipeline.Enqueue(sentence.Segment);
            }
        }

        if (sentenceAccepted)
        {
            // An accepted sentence invalidates every older preview. The rest of
            // the pending caption is sent to a preview only by RaisePending below.
            _englishPreview?.Clear();
            _spanishPreview?.Clear();
        }

        RaisePending(update.PendingLanguage, update.PendingText, translationEnabled);
    }

    private void OnPipelineTranslated(object? sender, TranslatedSegment translated)
    {
        // Raised on a pipeline worker thread: enqueue it, the session worker
        // raises SentenceTranslated on its own thread. Both pipelines share
        // this handler, so the language comes from the source worker id.
        SpokenLanguage language = translated.Source.WorkerId == _english.WorkerId
            ? SpokenLanguage.English
            : SpokenLanguage.Spanish;

        _queue?.Writer.TryWrite(new SessionItem(null, language, translated));
    }

    private void OnPreviewTranslated(object? sender, PreviewTranslation translated)
    {
        // Raised on a preview worker thread: enqueue it, the session worker
        // raises PendingTranslated on its own thread after checking freshness.
        SpokenLanguage language;
        if (ReferenceEquals(sender, _englishPreview))
        {
            language = SpokenLanguage.English;
        }
        else if (ReferenceEquals(sender, _spanishPreview))
        {
            language = SpokenLanguage.Spanish;
        }
        else
        {
            return;
        }

        _queue?.Writer.TryWrite(new SessionItem(null, language, Preview: translated));
    }

    private void RaisePending(SpokenLanguage? language, string text, bool translationEnabled)
    {
        if (_lastPending.Language == language && _lastPending.Text == text)
        {
            return; // nothing changed
        }

        bool languageChanged = _lastPending.Language != language;
        if (languageChanged || text.Length == 0)
        {
            _previewSentence++;
        }

        _lastPending = (language, text);
        if (language is null || text.Length == 0)
        {
            _englishPreview?.Clear();
            _spanishPreview?.Clear();
        }
        else if (translationEnabled)
        {
            UpdatePreview(language.Value, text);
        }

        SafeInvoke(PendingChanged, this, new PendingCaption(language, text));
    }

    private void UpdatePreview(SpokenLanguage language, string text)
    {
        PreviewTranslator? preview = language == SpokenLanguage.English
            ? _englishPreview
            : _spanishPreview;
        PreviewTranslator? other = language == SpokenLanguage.English
            ? _spanishPreview
            : _englishPreview;
        other?.Clear();
        preview?.Update(_previewSentence, text);
    }

    // One subscriber's exception must not end the worker or affect anyone else.
    private static void SafeInvoke<T>(EventHandler<T>? handler, object sender, T args)
    {
        if (handler is null)
        {
            return;
        }

        foreach (Delegate subscriber in handler.GetInvocationList())
        {
            try
            {
                ((EventHandler<T>)subscriber).Invoke(sender, args);
            }
            catch
            {
                // Swallowed on purpose: a throwing subscriber is the
                // subscriber's problem, and the session keeps running.
            }
        }
    }
}