using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// A translation produced for an unfinished sentence. <see cref="Source"/> is
/// the text that was sent to the provider, not necessarily the newest text.
/// </summary>
/// <param name="Sentence">The sentence identifier supplied to <see cref="PreviewTranslator.Update"/>.</param>
/// <param name="Source">The source text of the request that produced this translation.</param>
/// <param name="Translation">The translated text returned by the provider.</param>
public sealed record PreviewTranslation(long Sentence, string Source, string Translation);

/// <summary>
/// Translates the newest unfinished sentence repeatedly, without waiting for
/// the sentence to finish. Requests start after several changes or an idle
/// delay. Only one provider request runs at a time, and request starts are
/// separated by <paramref name="minInterval"/>.
/// </summary>
/// <remarks>
/// This class is not connected to the UI yet. It does not log caption text or
/// provider errors. An exception from a subscriber is deliberately swallowed.
/// </remarks>
public sealed class PreviewTranslator : IAsyncDisposable
{
    private readonly ITranslationProvider _provider;
    private readonly string _sourceLanguage;
    private readonly string _targetLanguage;
    private readonly TimeProvider _time;
    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _failurePause;
    private readonly int _changesPerRequest;
    private readonly TimeSpan _idleDelay;
    private readonly object _sync = new();
    private readonly Task _worker;
    private readonly HashSet<TextUpdate> _sent = [];

    private TextUpdate? _lastUpdate;
    private TextUpdate? _latest;
    private TextUpdate? _waiting;
    private Request? _active;
    private TaskCompletionSource _change = NewChange();
    private Task? _ready;
    private long _epoch;
    private bool _disposed;
    private bool _hasRequestStart;
    private long _lastRequestStart;
    private bool _hasFailure;
    private long _failureStart;
    private int _changeCount;
    private long _lastChange;
    private bool _hasLastChange;

    /// <summary>
    /// Raised for a successful, non-empty translation whose sentence is still
    /// the newest sentence. The event is raised even if a newer text of that
    /// sentence is waiting for its own request.
    /// </summary>
    public event EventHandler<PreviewTranslation>? Translated;

    /// <summary>Creates a preview translator.</summary>
    /// <param name="provider">The backend that translates each request.</param>
    /// <param name="sourceLanguage">The source language display name.</param>
    /// <param name="targetLanguage">The target language display name.</param>
    /// <param name="time">The clock and timer source used for all delays.</param>
    /// <param name="minInterval">The minimum time between request starts.</param>
    /// <param name="failurePause">The pause after a failed, empty, or throwing request.</param>
    /// <param name="changesPerRequest">The number of changes that makes the newest text due.</param>
    /// <param name="idleDelay">The quiet period after which an unsent text becomes due.</param>
    public PreviewTranslator(
        ITranslationProvider provider,
        string sourceLanguage,
        string targetLanguage,
        TimeProvider time,
        TimeSpan minInterval,
        TimeSpan failurePause,
        int changesPerRequest,
        TimeSpan idleDelay)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(sourceLanguage);
        ArgumentNullException.ThrowIfNull(targetLanguage);
        ArgumentNullException.ThrowIfNull(time);
        if (minInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(minInterval));
        }

        if (failurePause < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(failurePause));
        }

        if (changesPerRequest < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(changesPerRequest));
        }

        if (idleDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(idleDelay));
        }

        _provider = provider;
        _sourceLanguage = sourceLanguage;
        _targetLanguage = targetLanguage;
        _time = time;
        _minInterval = minInterval;
        _failurePause = failurePause;
        _changesPerRequest = changesPerRequest;
        _idleDelay = idleDelay;
        _worker = Task.Run(RunAsync);
    }

    /// <summary>
    /// Supplies the newest text of a sentence. This method does not wait for
    /// the provider. Unsent older text is replaced by newer text.
    /// </summary>
    /// <param name="sentence">The sentence identifier.</param>
    /// <param name="text">The newest source text.</param>
    public void Update(long sentence, string text)
    {
        // Treat a null supplied through a nullable-disabled caller as empty;
        // it is not sendable and must not cause an exception containing text.
        TextUpdate update = new(sentence, text ?? string.Empty);
        lock (_sync)
        {
            if (_disposed || _lastUpdate is TextUpdate previous && previous == update)
            {
                return;
            }

            bool newSentence = _lastUpdate is not TextUpdate last || last.Sentence != update.Sentence;
            bool textChanged = _lastUpdate is not TextUpdate lastUpdate || lastUpdate.Text != update.Text;
            if (newSentence)
            {
                ResetChangeLocked();
                _sent.Clear();
            }

            _lastUpdate = update;
            _latest = update;
            if (WordCounter.Count(update.Text) < 2)
            {
                ResetChangeLocked();
                _waiting = null;
            }
            else
            {
                if (newSentence || textChanged)
                {
                    _changeCount++;
                    _lastChange = _time.GetTimestamp();
                    _hasLastChange = true;
                }

                _waiting = update;
            }

            SignalLocked();
        }
    }

    /// <summary>
    /// Drops all waiting text and cancels the running request, if any. The
    /// canceled request's answer is never raised. Clear does not wait for a
    /// provider that ignores cancellation; <see cref="DisposeAsync"/> does.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            StopLocked();
        }
    }

    /// <summary>
    /// Prevents new requests until <paramref name="ready"/> completes, however
    /// it completes. A later call replaces the earlier wait.
    /// </summary>
    /// <param name="ready">The task that releases preview requests.</param>
    public void WaitFor(Task ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _ready = ready;
            SignalLocked();
        }

        _ = ready.ContinueWith(
            static (task, state) => ((PreviewTranslator)state!).ReadyCompleted(task),
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Clears the translator, cancels its running request, and waits for that
    /// request and the worker to end. Updates after disposal are ignored.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task worker;
        lock (_sync)
        {
            if (!_disposed)
            {
                _disposed = true;
                StopLocked();
            }

            worker = _worker;
        }

        await worker.ConfigureAwait(false);
    }

    private static TaskCompletionSource NewChange() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Clears state and cancels the active request while holding _sync.</summary>
    private void StopLocked()
    {
        _epoch++;
        _lastUpdate = null;
        _latest = null;
        _waiting = null;
        ResetChangeLocked();
        _sent.Clear();
        TryCancel(_active?.Cancellation);
        SignalLocked();
    }

    private void ResetChangeLocked()
    {
        _changeCount = 0;
        _lastChange = 0;
        _hasLastChange = false;
    }

    private static void TryCancel(CancellationTokenSource? cancellation)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (Exception)
        {
            // Cancellation callbacks belong to the provider. They must not
            // make Clear or DisposeAsync expose provider text or fail.
        }
    }

    /// <summary>Signals the worker and installs a fresh unsignaled source.</summary>
    private void SignalLocked()
    {
        _change.TrySetResult();
        _change = NewChange();
    }

    private void ReadyCompleted(Task ready)
    {
        // Observe a failed readiness task; its completion still releases the
        // preview gate, and its exception must not fault the worker.
        _ = ready.Exception;
        lock (_sync)
        {
            if (!_disposed && ReferenceEquals(_ready, ready))
            {
                SignalLocked();
            }
        }
    }

    private TimeSpan NextRequestDelayLocked()
    {
        TimeSpan delay = TimeSpan.Zero;
        if (_hasRequestStart)
        {
            delay = _minInterval - _time.GetElapsedTime(_lastRequestStart);
        }

        if (_hasFailure)
        {
            TimeSpan failureDelay = _failurePause - _time.GetElapsedTime(_failureStart);
            if (failureDelay > delay)
            {
                delay = failureDelay;
            }
        }

        return delay;
    }

    private bool IsDueLocked(TextUpdate pending)
    {
        if (_changeCount >= _changesPerRequest)
        {
            return true;
        }

        return _hasLastChange &&
            _time.GetElapsedTime(_lastChange) >= _idleDelay &&
            !_sent.Contains(pending);
    }

    private TimeSpan IdleDelayLocked(TextUpdate pending)
    {
        if (!_hasLastChange || _sent.Contains(pending))
        {
            return Timeout.InfiniteTimeSpan;
        }

        TimeSpan remaining = _idleDelay - _time.GetElapsedTime(_lastChange);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// The single worker. It claims at most one request, awaits its answer,
    /// and then waits for either a newer update or the next permitted start.
    /// </summary>
    private async Task RunAsync()
    {
        while (true)
        {
            Request? request = null;
            Task change;
            TimeSpan delay = Timeout.InfiniteTimeSpan;

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                change = _change.Task;
                if (_active is null && _waiting is TextUpdate pending)
                {
                    if (IsDueLocked(pending))
                    {
                        TimeSpan nextDelay = NextRequestDelayLocked();
                        if (nextDelay <= TimeSpan.Zero)
                        {
                            if (_ready is null || _ready.IsCompleted)
                            {
                                request = StartRequestLocked(pending);
                            }
                        }
                        else
                        {
                            delay = nextDelay;
                        }
                    }
                    else
                    {
                        delay = IdleDelayLocked(pending);
                    }
                }
            }

            if (request is not null)
            {
                await RunRequestAsync(request).ConfigureAwait(false);
                continue;
            }

            await WaitForChangeAsync(change, delay).ConfigureAwait(false);
        }
    }

    private Request StartRequestLocked(TextUpdate pending)
    {
        CancellationTokenSource cancellation = new();
        Request request = new(pending.Sentence, pending.Text, _epoch, cancellation);
        _active = request;
        _waiting = null;
        _sent.Add(pending);
        ResetChangeLocked();
        _lastRequestStart = _time.GetTimestamp();
        _hasRequestStart = true;
        return request;
    }

    private async Task WaitForChangeAsync(Task change, TimeSpan delay)
    {
        if (delay == Timeout.InfiniteTimeSpan)
        {
            await change.ConfigureAwait(false);
            return;
        }

        using CancellationTokenSource delayCancellation = new();
        Task delayTask = Task.Delay(delay, _time, delayCancellation.Token);
        Task winner = await Task.WhenAny(change, delayTask).ConfigureAwait(false);
        if (winner == change)
        {
            try
            {
                delayCancellation.Cancel();
                await delayTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The update won the race; the delay is no longer needed.
            }
        }
    }

    private async Task RunRequestAsync(Request request)
    {
        TranslationResult? result = null;
        bool threw = false;

        try
        {
            if (request.Cancellation.IsCancellationRequested)
            {
                CompleteRequest(request, null, false);
                return;
            }

            TranslationRequest translationRequest = new(
                request.Text,
                _sourceLanguage,
                _targetLanguage,
                Array.Empty<TranslationContextItem>());
            result = await _provider.TranslateAsync(
                translationRequest,
                request.Cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.Cancellation.IsCancellationRequested)
        {
            // Clear or DisposeAsync canceled this request. Its outcome is
            // ignored, including the failure pause.
        }
        catch (Exception)
        {
            // Provider exceptions, including a provider-initiated cancellation,
            // are failures. No exception or request text is retained or logged.
            threw = true;
        }

        CompleteRequest(request, result, threw);
    }

    private void CompleteRequest(Request request, TranslationResult? result, bool threw)
    {
        PreviewTranslation? preview = null;
        lock (_sync)
        {
            if (ReferenceEquals(_active, request))
            {
                _active = null;
            }

            if (request.Epoch == _epoch && !_disposed &&
                !request.Cancellation.IsCancellationRequested)
            {
                if (!threw && result is { IsSuccess: true } &&
                    !string.IsNullOrWhiteSpace(result.Text))
                {
                    if (_latest is TextUpdate latest && latest.Sentence == request.Sentence)
                    {
                        preview = new PreviewTranslation(
                            request.Sentence,
                            request.Text,
                            result.Text);
                    }
                }
                else
                {
                    _failureStart = _time.GetTimestamp();
                    _hasFailure = true;
                }
            }
        }

        try
        {
            request.Cancellation.Dispose();
        }
        catch (Exception)
        {
            // Disposal is best-effort; no provider data can be exposed here.
        }

        if (preview is not null)
        {
            RaiseTranslated(preview);
        }
    }

    private void RaiseTranslated(PreviewTranslation preview)
    {
        EventHandler<PreviewTranslation>? handlers = Translated;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<PreviewTranslation>)handler)(this, preview);
            }
            catch (Exception)
            {
                // One subscriber cannot prevent the others or the worker.
            }
        }
    }

    private readonly record struct TextUpdate(long Sentence, string Text);

    private sealed class Request
    {
        public Request(long sentence, string text, long epoch, CancellationTokenSource cancellation)
        {
            Sentence = sentence;
            Text = text;
            Epoch = epoch;
            Cancellation = cancellation;
        }

        public long Sentence { get; }
        public string Text { get; }
        public long Epoch { get; }
        public CancellationTokenSource Cancellation { get; }
    }
}
