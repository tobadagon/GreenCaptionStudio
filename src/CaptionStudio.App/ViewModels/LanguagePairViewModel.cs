using System.ComponentModel;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;

namespace CaptionStudio.App.ViewModels;

/// <summary>Chooses and persists the two languages used by a conversation.</summary>
public sealed class LanguagePairViewModel : ViewModelBase
{
    private readonly AppConfig _config;
    private readonly IConfigStore _store;
    private readonly Func<string?> _readHostLanguage;
    private readonly Func<IReadOnlyList<string>>? _readSpeechLanguages;
    private readonly SessionViewModel _session;
    private readonly ConversationViewModel _conversation;

    private CaptionLanguage _first;
    private CaptionLanguage _second;
    private string _hostNote = string.Empty;
    private string _speechNote = string.Empty;
    private bool _isBusy;
    private bool _restoreAutomaticMode;
    private bool _changingAutomaticMode;
    private string _message = string.Empty;

    public LanguagePairViewModel(
        AppConfig config,
        IConfigStore store,
        Func<string?> readHostLanguage,
        SessionViewModel session,
        ConversationViewModel conversation,
        Func<IReadOnlyList<string>>? readSpeechLanguages = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(readHostLanguage);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(conversation);

        _config = config;
        _store = store;
        _readHostLanguage = readHostLanguage;
        _readSpeechLanguages = readSpeechLanguages;
        _session = session;
        _conversation = conversation;
        Choices = CaptionLanguages.All;

        CaptionLanguage? first = CaptionLanguages.Find(config.FirstLanguage);
        CaptionLanguage? second = CaptionLanguages.Find(config.SecondLanguage);
        if (first is null
            || second is null
            || string.Equals(first.Language, second.Language, StringComparison.OrdinalIgnoreCase))
        {
            first = CaptionLanguages.Find("en-US");
            second = CaptionLanguages.Find("es-MX");
            config.FirstLanguage = first!.Code;
            config.SecondLanguage = second!.Code;
        }

        _first = first!;
        _second = second!;
        _conversation.FirstLanguageName = _first.ShortName;
        _conversation.SecondLanguageName = _second.ShortName;
        _session.PropertyChanged += OnSessionPropertyChanged;
        RefreshHostNote();
        UpdateAutomaticMode();
    }

    /// <summary>All languages that can be selected.</summary>
    public IReadOnlyList<CaptionLanguage> Choices { get; }

    /// <summary>The language heard on this computer.</summary>
    public CaptionLanguage First
    {
        get => _first;
        set => _ = SetFirstAsync(value);
    }

    /// <summary>The language heard in the sandbox.</summary>
    public CaptionLanguage Second
    {
        get => _second;
        set => _ = SetSecondAsync(value);
    }

    /// <summary>Why the first language may need to be selected in Live Captions.</summary>
    public string HostNote
    {
        get => _hostNote;
        private set => SetProperty(ref _hostNote, value);
    }

    /// <summary>Why a selected language's speech recognition may be missing.</summary>
    public string SpeechNote
    {
        get => _speechNote;
        private set => SetProperty(ref _speechNote, value);
    }

    /// <summary>Whether automatic language detection supports both selected languages.</summary>
    public bool IsAutomaticAvailable =>
        LanguageScorer.TryCreate(First.Language, Second.Language) is not null;

    /// <summary>Whether a language change is currently in progress.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanChoose));
            }
        }
    }

    /// <summary>Whether a language choice can currently be made.</summary>
    public bool CanChoose =>
        !IsBusy
        && _session.State != ServiceState.Starting
        && _session.State != ServiceState.Stopping;

    /// <summary>A persistence error, or an empty string after a successful change.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>Changes the first language.</summary>
    public Task SetFirstAsync(CaptionLanguage language) => ChangeAsync(language, true);

    /// <summary>Changes the second language.</summary>
    public Task SetSecondAsync(CaptionLanguage language) => ChangeAsync(language, false);

    /// <summary>Re-reads the host language and refreshes <see cref="HostNote"/>.</summary>
    public void RefreshHostNote() => RefreshHostNote(ReadHostLanguage());

    private async Task ChangeAsync(CaptionLanguage language, bool firstSide)
    {
        if (language is null
            || !CanChoose
            || (firstSide ? language == First : language == Second))
        {
            return;
        }

        IsBusy = true;
        Message = string.Empty;
        try
        {
            bool wasRunning = _session.State == ServiceState.Running;
            if (wasRunning)
            {
                await _session.StopAsync();
            }

            CaptionLanguage oldFirst = _first;
            CaptionLanguage oldSecond = _second;
            CaptionLanguage newFirst = firstSide ? language : oldFirst;
            CaptionLanguage newSecond = firstSide ? oldSecond : language;

            if (firstSide && SameLanguage(language, oldSecond))
            {
                newSecond = oldFirst;
            }
            else if (!firstSide && SameLanguage(language, oldFirst))
            {
                newFirst = oldSecond;
            }

            string? hostLanguage = ReadHostLanguage();
            string? hostPrimary = PrimaryLanguage(hostLanguage);
            if (hostPrimary is not null
                && string.Equals(hostPrimary, newSecond.Language, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(hostPrimary, newFirst.Language, StringComparison.OrdinalIgnoreCase))
            {
                (newFirst, newSecond) = (newSecond, newFirst);
            }

            _first = newFirst;
            _second = newSecond;
            _config.FirstLanguage = newFirst.Code;
            _config.SecondLanguage = newSecond.Code;
            _conversation.FirstLanguageName = newFirst.ShortName;
            _conversation.SecondLanguageName = newSecond.ShortName;

            OnPropertyChanged(nameof(First));
            OnPropertyChanged(nameof(Second));
            RefreshHostNote(hostLanguage);
            OnPropertyChanged(nameof(IsAutomaticAvailable));
            UpdateAutomaticMode();

            try
            {
                await _store.SaveAsync(_config);
                Message = string.Empty;
            }
            catch
            {
                Message = "The languages could not be saved.";
            }

            if (wasRunning && string.IsNullOrEmpty(SpeechNote))
            {
                await _session.StartAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RefreshHostNote(string? hostLanguage)
    {
        string? hostPrimary = PrimaryLanguage(hostLanguage);
        HostNote = hostPrimary is not null
            && string.Equals(hostPrimary, First.Language, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : $"Set Windows Live Captions to {First.ShortName} before you press Start.";
        RefreshSpeechNote();
    }

    private void RefreshSpeechNote()
    {
        if (_readSpeechLanguages is null)
        {
            SpeechNote = string.Empty;
            return;
        }

        try
        {
            IReadOnlyList<string> speechLanguages = _readSpeechLanguages();
            if (!HasSpeechLanguage(speechLanguages, First))
            {
                SpeechNote = $"{First.Name} is not installed in Windows yet. Open Settings to see what to do.";
            }
            else if (!HasSpeechLanguage(speechLanguages, Second))
            {
                SpeechNote = $"{Second.Name} is not installed in Windows yet. Open Settings to see what to do.";
            }
            else
            {
                SpeechNote = string.Empty;
            }
        }
        catch
        {
            SpeechNote = string.Empty;
        }
    }

    private static bool HasSpeechLanguage(
        IReadOnlyList<string> speechLanguages, CaptionLanguage language) =>
        speechLanguages.Any(candidate =>
            string.Equals(candidate, language.Code, StringComparison.OrdinalIgnoreCase));

    private string? ReadHostLanguage()
    {
        try
        {
            return _readHostLanguage();
        }
        catch
        {
            return null;
        }
    }

    private void UpdateAutomaticMode()
    {
        if (!IsAutomaticAvailable && _session.Mode == LanguageMode.Automatic)
        {
            _restoreAutomaticMode = true;
            SetSessionMode(LanguageMode.English);
        }
        else if (IsAutomaticAvailable
            && _restoreAutomaticMode
            && _session.Mode == LanguageMode.English)
        {
            _restoreAutomaticMode = false;
            SetSessionMode(LanguageMode.Automatic);
        }
    }

    private void SetSessionMode(LanguageMode mode)
    {
        _changingAutomaticMode = true;
        try
        {
            _session.Mode = mode;
        }
        finally
        {
            _changingAutomaticMode = false;
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.Mode) && !_changingAutomaticMode)
        {
            _restoreAutomaticMode = false;
        }

        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName == nameof(SessionViewModel.State))
        {
            OnPropertyChanged(nameof(CanChoose));
        }
    }

    private static bool SameLanguage(CaptionLanguage left, CaptionLanguage right) =>
        string.Equals(left.Language, right.Language, StringComparison.OrdinalIgnoreCase);

    private static string? PrimaryLanguage(string? code)
    {
        if (code is null)
        {
            return null;
        }

        int separator = code.IndexOf('-');
        return separator < 0 ? code : code[..separator];
    }
}
