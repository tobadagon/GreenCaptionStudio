using System.ComponentModel;
using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// Runs one caption session and projects its events into a
/// <see cref="ConversationViewModel"/>. Commands are used on the UI thread;
/// session events are marshalled through <see cref="Action{T}"/> posted actions.
/// </summary>
public sealed class SessionViewModel : ViewModelBase
{
    private const string StoppedBeforeTranslation = "Stopped before the translation arrived.";

    private readonly ConversationViewModel _conversation;
    private readonly Func<ICaptionSession>? _createSession;
    private readonly Action<Action> _post;
    private readonly RelayCommand _startCommand;
    private readonly RelayCommand _stopCommand;
    private readonly RelayCommand _toggleEngineWindowsCommand;

    private volatile SessionContext? _current;
    private ServiceState _state = ServiceState.Disconnected;
    private string _message;
    private LanguageMode _mode = LanguageMode.Automatic;
    private bool _areEngineWindowsHidden = true;
    private bool _isStartBlocked;

    public SessionViewModel(
        ConversationViewModel conversation,
        Func<ICaptionSession>? createSession,
        string unavailableReason,
        Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        ArgumentNullException.ThrowIfNull(unavailableReason);
        ArgumentNullException.ThrowIfNull(post);

        _conversation = conversation;
        _createSession = createSession;
        _post = post;
        _message = createSession is null ? unavailableReason : string.Empty;
        _conversation.PropertyChanged += OnConversationPropertyChanged;

        _startCommand = new RelayCommand(() => _ = StartAsync(), CanStart);
        _stopCommand = new RelayCommand(() => _ = StopAsync(), CanStop);
        _toggleEngineWindowsCommand = new RelayCommand(
            () => _ = ToggleEngineWindowsAsync(), () => IsAvailable);
        StartCommand = _startCommand;
        StopCommand = _stopCommand;
        ToggleEngineWindowsCommand = _toggleEngineWindowsCommand;
    }

    /// <summary>The current lifecycle state.</summary>
    public ServiceState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StatusText));
                _startCommand.RaiseCanExecuteChanged();
                _stopCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The lifecycle state as it should be displayed.</summary>
    public string StatusText => State switch
    {
        ServiceState.Disconnected => "Stopped",
        ServiceState.Starting => "Starting…",
        ServiceState.Running => "Running",
        ServiceState.Stopping => "Stopping…",
        ServiceState.Error => "Error",
        _ => "Stopped",
    };

    /// <summary>A reason captions are unavailable or an operation failed.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>Whether this session can be started when a session factory was supplied.</summary>
    public bool IsAvailable => _createSession is not null;

    /// <summary>Whether an installer is preventing captions from starting.</summary>
    public bool IsStartBlocked
    {
        get => _isStartBlocked;
        set
        {
            if (SetProperty(ref _isStartBlocked, value))
            {
                _startCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Starts a new session when one is available and stopped.</summary>
    public ICommand StartCommand { get; }

    /// <summary>Stops the running session.</summary>
    public ICommand StopCommand { get; }

    /// <summary>Shows or hides the two Live Captions windows.</summary>
    public ICommand ToggleEngineWindowsCommand { get; }

    /// <summary>Whether the Live Captions windows are currently hidden.</summary>
    public bool AreEngineWindowsHidden
    {
        get => _areEngineWindowsHidden;
        private set
        {
            if (SetProperty(ref _areEngineWindowsHidden, value))
            {
                OnPropertyChanged(nameof(EngineWindowsText));
            }
        }
    }

    /// <summary>The action offered by the engine-window button.</summary>
    public string EngineWindowsText => AreEngineWindowsHidden
        ? "Show Live Captions"
        : "Hide Live Captions";

    /// <summary>The language mode applied to the current and future sessions.</summary>
    public LanguageMode Mode
    {
        get => _mode;
        set
        {
            if (SetProperty(ref _mode, value))
            {
                _current?.Session.Mode = value;
                OnPropertyChanged(nameof(IsAutomatic));
                OnPropertyChanged(nameof(IsEnglishOnly));
                OnPropertyChanged(nameof(IsSpanishOnly));
            }
        }
    }

    /// <summary>Whether sentences should use automatic language detection.</summary>
    public bool IsAutomatic
    {
        get => Mode == LanguageMode.Automatic;
        set
        {
            if (value)
            {
                Mode = LanguageMode.Automatic;
            }
        }
    }

    /// <summary>Whether every sentence should use the English recognizer.</summary>
    public bool IsEnglishOnly
    {
        get => Mode == LanguageMode.English;
        set
        {
            if (value)
            {
                Mode = LanguageMode.English;
            }
        }
    }

    /// <summary>Whether every sentence should use the Spanish recognizer.</summary>
    public bool IsSpanishOnly
    {
        get => Mode == LanguageMode.Spanish;
        set
        {
            if (value)
            {
                Mode = LanguageMode.Spanish;
            }
        }
    }

    /// <summary>Starts a session. This method does not propagate session failures.</summary>
    public async Task StartAsync()
    {
        if (!CanStart())
        {
            return;
        }

        State = ServiceState.Starting;
        Message = string.Empty;
        _current = null;
        SessionContext? context = null;

        try
        {
            ICaptionSession session = _createSession!()
                ?? throw new InvalidOperationException("The session factory returned null.");
            context = new SessionContext(this, session);
            _current = context;
            session.Mode = Mode;
            session.TranslationEnabled = _conversation.ShowTranslation;
            await session.SetEngineHiddenAsync(AreEngineWindowsHidden).ConfigureAwait(false);
            Subscribe(context);
            _conversation.StartNewBlock();
            await session.StartAsync().ConfigureAwait(false);
            _post(() => CompleteStart(context));
        }
        catch (Exception ex)
        {
            if (context?.FailureMessage is not null)
            {
                // The failure event already posted its own cleanup.
                return;
            }

            if (context is not null)
            {
                context.EventsEnabled = false;
                TryUnsubscribe(context);
                try
                {
                    await context.Session.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // The start error is the useful error for the caller.
                }
            }

            _post(() => CompleteStartFailure(context, ex));
        }
    }

    /// <summary>Stops and disposes the running session. This method never propagates session failures.</summary>
    public async Task StopAsync()
    {
        if (State != ServiceState.Running || _current is not { } context)
        {
            return;
        }

        context.StopRequested = true;
        State = ServiceState.Stopping;
        await CleanupAsync(context, null).ConfigureAwait(false);
    }

    private async Task ToggleEngineWindowsAsync()
    {
        bool hidden = !AreEngineWindowsHidden;
        AreEngineWindowsHidden = hidden;
        SessionContext? context = _current;
        if (context is null)
        {
            return;
        }

        try
        {
            await context.Session.SetEngineHiddenAsync(hidden).ConfigureAwait(false);
        }
        catch
        {
            // Keep the selected preference for the next session.
        }
    }

    private bool CanStart() =>
        !IsStartBlocked
        && _createSession is not null
        && (State == ServiceState.Disconnected || State == ServiceState.Error);

    private bool CanStop() => State == ServiceState.Running;

    private void CompleteStart(SessionContext context)
    {
        if (!IsCurrent(context)
            || context.StopRequested
            || context.FailureMessage is not null
            || State != ServiceState.Starting)
        {
            return;
        }

        Message = string.Empty;
        State = ServiceState.Running;
    }

    private void CompleteStartFailure(SessionContext? context, Exception error)
    {
        if (context is not null)
        {
            if (!IsCurrent(context))
            {
                return;
            }
        }
        else if (_current is not null)
        {
            return;
        }

        _current = null;
        ClearConversation(context);
        Message = "Could not start: " + error.Message;
        State = ServiceState.Error;
    }

    private async Task CleanupAsync(SessionContext context, string? failureMessage)
    {
        Exception? cleanupError = null;
        try
        {
            await context.Session.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            cleanupError = ex;
        }

        try
        {
            await context.Session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            cleanupError ??= ex;
        }

        context.EventsEnabled = false;
        try
        {
            Unsubscribe(context);
        }
        catch (Exception ex)
        {
            cleanupError ??= ex;
        }

        _post(() => CompleteStop(context, cleanupError, failureMessage));
    }

    private void CompleteStop(SessionContext context, Exception? cleanupError, string? failureMessage)
    {
        // A late completion belongs to an old session and must not touch either
        // the new session's state or its conversation.
        if (!IsCurrent(context))
        {
            return;
        }

        string? finalFailure = failureMessage ?? context.FailureMessage;

        // Remove the context before raising any entry notifications. A handler
        // therefore cannot start a new session in the middle of this cleanup.
        _current = null;
        ClearConversation(context);

        if (finalFailure is not null)
        {
            Message = finalFailure;
            State = ServiceState.Error;
        }
        else if (cleanupError is not null)
        {
            Message = "Could not stop cleanly: " + cleanupError.Message;
            State = ServiceState.Error;
        }
        else
        {
            Message = string.Empty;
            State = ServiceState.Disconnected;
        }
    }

    private void ClearConversation(SessionContext? context)
    {
        if (context is not null)
        {
            foreach ((ConversationEntryViewModel entry, int sentence) in context.Waiting.Values)
            {
                entry.SetError(StoppedBeforeTranslation, sentence);
            }

            context.Waiting.Clear();
        }

        _conversation.SetPending(null, string.Empty);
    }

    private void OnAccepted(SessionContext context, AcceptedSentence accepted)
    {
        if (!CanPostEvent(context))
        {
            return;
        }

        _post(() =>
        {
            if (!IsCurrent(context))
            {
                return;
            }

            CaptionSegment segment = accepted.Segment;
            (ConversationEntryViewModel entry, int sentence) = _conversation.AddSentence(
                accepted.Language, segment.Text, segment.CompletedAtUtc);

            if (accepted.WillTranslate)
            {
                context.Waiting.Add(segment, (entry, sentence));
            }
            else
            {
                entry.SetUntranslated(sentence);
            }
        });
    }

    private void OnTranslated(SessionContext context, TranslatedSegment translated)
    {
        if (!CanPostEvent(context))
        {
            return;
        }

        _post(() =>
        {
            if (!IsCurrent(context)
                || !context.Waiting.TryGetValue(translated.Source, out var waiting))
            {
                return;
            }

            if (translated.Translation is not null)
            {
                waiting.Entry.SetTranslation(translated.Translation, waiting.Sentence);
                context.Waiting.Remove(translated.Source);
            }
            else if (translated.Error is not null)
            {
                waiting.Entry.SetError(translated.Error, waiting.Sentence);
                context.Waiting.Remove(translated.Source);
            }
        });
    }

    private void OnPending(SessionContext context, PendingCaption pending)
    {
        if (!CanPostEvent(context))
        {
            return;
        }

        _post(() =>
        {
            if (IsCurrent(context))
            {
                _conversation.SetPending(pending.Language, pending.Text);
            }
        });
    }

    private void OnPendingTranslation(SessionContext context, PendingTranslation pending)
    {
        if (!CanPostEvent(context))
        {
            return;
        }

        _post(() =>
        {
            if (IsCurrent(context))
            {
                _conversation.SetPendingTranslation(pending.Translation);
            }
        });
    }

    private void OnFailed(SessionContext context, Exception error)
    {
        // Decide when the event arrived, not when its posted action runs. A
        // failure posted while running must survive a stop requested before
        // the UI thread gets to it; a failure during a stop is ignored.
        if (!CanPostEvent(context) || context.StopRequested
            || (State != ServiceState.Starting && State != ServiceState.Running))
        {
            return;
        }

        string message = "Captions stopped because of an error: " + error.Message;
        // Record the arrival now so a queued start completion cannot show Running.
        context.FailureMessage ??= message;
        _post(() =>
        {
            if (!IsCurrent(context))
            {
                return;
            }

            if (context.StopRequested)
            {
                // StopAsync already owns the cleanup. Remember the earlier
                // failure so its finalization cannot report a clean stop.
                context.FailureMessage ??= message;
                Message = message;
                return;
            }

            context.StopRequested = true;
            Message = message;
            State = ServiceState.Stopping;
            _ = CleanupAsync(context, message);
        });
    }

    private void OnConversationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversationViewModel.View)
            && _current is { } context)
        {
            context.Session.TranslationEnabled = _conversation.ShowTranslation;
        }
    }

    private bool CanPostEvent(SessionContext context) =>
        context.EventsEnabled && IsCurrent(context);

    private bool IsCurrent(SessionContext context) => ReferenceEquals(_current, context);

    private void Subscribe(SessionContext context)
    {
        context.Session.SentenceAccepted += context.Accepted;
        context.Session.SentenceTranslated += context.Translated;
        context.Session.PendingChanged += context.Pending;
        context.Session.PendingTranslated += context.PendingTranslated;
        context.Session.Failed += context.Failed;
    }

    private void Unsubscribe(SessionContext context)
    {
        context.Session.SentenceAccepted -= context.Accepted;
        context.Session.SentenceTranslated -= context.Translated;
        context.Session.PendingChanged -= context.Pending;
        context.Session.PendingTranslated -= context.PendingTranslated;
        context.Session.Failed -= context.Failed;
    }

    private void TryUnsubscribe(SessionContext context)
    {
        try
        {
            Unsubscribe(context);
        }
        catch
        {
            // Disposal still has to happen when start failed.
        }
    }

    private sealed class SessionContext
    {
        public SessionContext(SessionViewModel owner, ICaptionSession session)
        {
            Session = session;
            Accepted = (_, accepted) => owner.OnAccepted(this, accepted);
            Translated = (_, translated) => owner.OnTranslated(this, translated);
            Pending = (_, pending) => owner.OnPending(this, pending);
            PendingTranslated = (_, pending) => owner.OnPendingTranslation(this, pending);
            Failed = (_, error) => owner.OnFailed(this, error);
        }

        public ICaptionSession Session { get; }

        public EventHandler<AcceptedSentence> Accepted { get; }

        public EventHandler<TranslatedSegment> Translated { get; }

        public EventHandler<PendingCaption> Pending { get; }

        public EventHandler<PendingTranslation> PendingTranslated { get; }

        public EventHandler<Exception> Failed { get; }

        public Dictionary<CaptionSegment, (ConversationEntryViewModel Entry, int Sentence)> Waiting { get; } =
            new(ReferenceEqualityComparer.Instance);

        public volatile bool EventsEnabled = true;

        public volatile bool StopRequested;

        public string? FailureMessage;
    }
}
