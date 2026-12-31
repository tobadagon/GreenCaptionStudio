using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for one large conversation view: the finished sentences in
/// order (each with its translation), newest last, plus the sentence being
/// spoken right now (<see cref="PendingText"/>). No entry is ever dropped
/// because of its number.
///
/// All members are used from the UI thread only; nothing here is thread safe.
/// </summary>
public sealed class ConversationViewModel : ViewModelBase
{
    /// <summary>Smallest allowed conversation text size.</summary>
    public const double MinTextSize = 14;

    /// <summary>Largest allowed conversation text size.</summary>
    public const double MaxTextSize = 48;

    private const double TextSizeStep = 2;

    // The 1.5 s of silence that ended the previous sentence come on top of it.
    private static readonly TimeSpan ParagraphPause = TimeSpan.FromSeconds(0.5);

    /// <summary>The translation is shown 4 points larger than the original text.</summary>
    private const double TranslationSizeOffset = 4;

    /// <summary>Shown after a successful copy.</summary>
    private const string CopiedMessage = "Copied.";

    /// <summary>Shown when the clipboard refused the text.</summary>
    private const string CopyFailedMessage = "Could not copy. Please try again.";

    private readonly RelayCommand _largerTextCommand;
    private readonly RelayCommand _smallerTextCommand;
    private readonly RelayCommand _jumpToNewestCommand;
    private readonly RelayCommand _clearCommand;
    private readonly RelayCommand _copyOriginalCommand;
    private readonly RelayCommand _copyTranslationCommand;
    private readonly RelayCommand _copyAllCommand;
    private readonly IClipboardService _clipboard;
    private readonly TimeProvider _time;
    private readonly ObservableCollection<ConversationEntryViewModel> _entries = new();
    private DateTime? _lastCompletedAtUtc;
    private ConversationEntryViewModel? _liveEntry;
    private bool _forceNewBlock;
    private string _pendingText = string.Empty;
    private SpokenLanguage? _pendingLanguage;
    private string _pendingTranslation = string.Empty;
    private double _textSize = MinTextSize;
    private CaptionView _view = CaptionView.Both;
    private bool _isFollowing = true;
    private bool _hasContent;
    private string _copyMessage = string.Empty;
    private string _firstLanguageName = "English";
    private string _secondLanguageName = "Spanish";

    public ConversationViewModel(IClipboardService clipboard, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        _clipboard = clipboard;
        _time = time ?? TimeProvider.System;

        Entries = new ReadOnlyObservableCollection<ConversationEntryViewModel>(_entries);

        _largerTextCommand = new RelayCommand(IncreaseTextSize, () => TextSize < MaxTextSize);
        _smallerTextCommand = new RelayCommand(DecreaseTextSize, () => TextSize > MinTextSize);
        LargerTextCommand = _largerTextCommand;
        SmallerTextCommand = _smallerTextCommand;
        _jumpToNewestCommand = new RelayCommand(() => IsFollowing = true, () => !IsFollowing);
        JumpToNewestCommand = _jumpToNewestCommand;
        _clearCommand = new RelayCommand(Clear, () => HasContent);
        ClearCommand = _clearCommand;
        _copyOriginalCommand = new RelayCommand(CopyOriginal, CanCopyEntry);
        CopyOriginalCommand = _copyOriginalCommand;
        _copyTranslationCommand = new RelayCommand(CopyTranslation, CanCopyTranslation);
        CopyTranslationCommand = _copyTranslationCommand;
        _copyAllCommand = new RelayCommand(CopyAll, HasCopyableSentences);
        CopyAllCommand = _copyAllCommand;
    }

    /// <summary>The blocks, oldest first and newest last, including the live block.</summary>
    public ReadOnlyObservableCollection<ConversationEntryViewModel> Entries { get; }

    /// <summary>The label used for new entries in the first language.</summary>
    public string FirstLanguageName
    {
        get => _firstLanguageName;
        set => SetProperty(ref _firstLanguageName, value);
    }

    /// <summary>The label used for new entries in the second language.</summary>
    public string SecondLanguageName
    {
        get => _secondLanguageName;
        set => SetProperty(ref _secondLanguageName, value);
    }

    /// <summary>The sentence being spoken right now; "" when nothing is pending.</summary>
    public string PendingText
    {
        get => _pendingText;
        private set => SetProperty(ref _pendingText, value);
    }

    /// <summary>The language of the pending sentence; null when it is unknown.</summary>
    public SpokenLanguage? PendingLanguage
    {
        get => _pendingLanguage;
        private set => SetProperty(ref _pendingLanguage, value);
    }

    /// <summary>The translation of the pending sentence; "" when none is available.</summary>
    public string PendingTranslation
    {
        get => _pendingTranslation;
        private set => SetProperty(ref _pendingTranslation, value);
    }

    /// <summary>True when there is at least one finished sentence or pending text.</summary>
    public bool HasContent
    {
        get => _hasContent;
        private set => SetProperty(ref _hasContent, value);
    }

    /// <summary>The conversation text size, between <see cref="MinTextSize"/> and <see cref="MaxTextSize"/>.</summary>
    public double TextSize
    {
        get => _textSize;
        private set
        {
            if (SetProperty(ref _textSize, value))
            {
                OnPropertyChanged(nameof(TranslationTextSize));
                OnPropertyChanged(nameof(OriginalTextSize));
            }
        }
    }

    /// <summary>The translation text size: <see cref="TextSize"/> plus 4.</summary>
    public double TranslationTextSize => _textSize + TranslationSizeOffset;

    /// <summary>The parts of the conversation shown by the Live Session view.</summary>
    public CaptionView View
    {
        get => _view;
        set
        {
            value = value switch
            {
                CaptionView.OriginalOnly => CaptionView.OriginalOnly,
                CaptionView.TranslationOnly => CaptionView.TranslationOnly,
                _ => CaptionView.Both,
            };
            if (SetProperty(ref _view, value))
            {
                OnPropertyChanged(nameof(ShowOriginal));
                OnPropertyChanged(nameof(ShowTranslation));
                OnPropertyChanged(nameof(OriginalTextSize));
                OnPropertyChanged(nameof(IsBothView));
                OnPropertyChanged(nameof(IsOriginalOnlyView));
                OnPropertyChanged(nameof(IsTranslationOnlyView));
            }
        }
    }

    /// <summary>Whether original sentences are shown.</summary>
    public bool ShowOriginal => EffectiveView != CaptionView.TranslationOnly;

    /// <summary>Whether translations are shown and requested from the session.</summary>
    public bool ShowTranslation => EffectiveView != CaptionView.OriginalOnly;

    /// <summary>The text size used for the original sentence display.</summary>
    public double OriginalTextSize => EffectiveView == CaptionView.OriginalOnly
        ? TranslationTextSize
        : TextSize;

    /// <summary>Whether both original sentences and translations are shown.</summary>
    public bool IsBothView
    {
        get => EffectiveView == CaptionView.Both;
        set
        {
            if (value)
            {
                View = CaptionView.Both;
            }
        }
    }

    /// <summary>Whether only original sentences are shown.</summary>
    public bool IsOriginalOnlyView
    {
        get => EffectiveView == CaptionView.OriginalOnly;
        set
        {
            if (value)
            {
                View = CaptionView.OriginalOnly;
            }
        }
    }

    /// <summary>Whether only translations are shown.</summary>
    public bool IsTranslationOnlyView
    {
        get => EffectiveView == CaptionView.TranslationOnly;
        set
        {
            if (value)
            {
                View = CaptionView.TranslationOnly;
            }
        }
    }

    private CaptionView EffectiveView => View switch
    {
        CaptionView.OriginalOnly => CaptionView.OriginalOnly,
        CaptionView.TranslationOnly => CaptionView.TranslationOnly,
        _ => CaptionView.Both,
    };

    /// <summary>
    /// True while the view follows new text (keeps the newest sentence in
    /// sight). The view sets it to false when the user scrolls back and to
    /// true when the user runs <see cref="JumpToNewestCommand"/>.
    /// </summary>
    public bool IsFollowing
    {
        get => _isFollowing;
        set
        {
            if (SetProperty(ref _isFollowing, value))
            {
                _jumpToNewestCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>
    /// Feedback for the last copy click: "Copied." when the clipboard took the
    /// text, "Could not copy. Please try again." when it refused. Empty while
    /// there is nothing to report; cleared when an entry is added or
    /// <see cref="ClearCommand"/> runs. Notifies.
    /// </summary>
    public string CopyMessage
    {
        get => _copyMessage;
        private set => SetProperty(ref _copyMessage, value);
    }

    /// <summary>Makes the conversation text two points larger; disabled at the maximum.</summary>
    public ICommand LargerTextCommand { get; }

    /// <summary>Makes the conversation text two points smaller; disabled at the minimum.</summary>
    public ICommand SmallerTextCommand { get; }

    /// <summary>Returns to the newest sentence; enabled only while not following.</summary>
    public ICommand JumpToNewestCommand { get; }

    /// <summary>Removes every sentence and the pending text; enabled only while there is content.</summary>
    public ICommand ClearCommand { get; }

    /// <summary>
    /// Copies one sentence's original text. The parameter must be a
    /// <see cref="ConversationEntryViewModel"/> with finished sentences; a null,
    /// wrong parameter, or live-only block cannot execute.
    /// </summary>
    public ICommand CopyOriginalCommand { get; }

    /// <summary>
    /// Copies one sentence's translation. The parameter must be a
    /// <see cref="ConversationEntryViewModel"/> that has a translation;
    /// anything else cannot execute.
    /// </summary>
    public ICommand CopyTranslationCommand { get; }

    /// <summary>
    /// Copies the whole conversation, oldest sentence first. Enabled only
    /// while there is at least one finished sentence; live-only blocks and
    /// live text are never copied.
    /// </summary>
    public ICommand CopyAllCommand { get; }

    /// <summary>
    /// Adds one finished sentence in a new block, newest last. Nothing is ever
    /// dropped because of its number.
    /// </summary>
    public ConversationEntryViewModel Add(SpokenLanguage language, string original, DateTime completedAtUtc)
    {
        // Add is the explicit new-block operation. Do not leave an older live
        // block after the new finished block.
        if (_liveEntry is not null)
        {
            SetPending(null, string.Empty);
        }

        _forceNewBlock = false;
        return AddFinishedEntry(language, original, completedAtUtc);
    }

    /// <summary>Adds a sentence to the appropriate block, newest last.</summary>
    public (ConversationEntryViewModel Entry, int Sentence) AddSentence(
        SpokenLanguage language, string original, DateTime completedAtUtc)
    {
        DateTime currentTime = _time.GetUtcNow().UtcDateTime;
        DateTime lastCompletedAtUtc = completedAtUtc > currentTime ? completedAtUtc : currentTime;

        ConversationEntryViewModel? live = _liveEntry;
        if (live is not null && live.Language == language && !_forceNewBlock)
        {
            // Keep this exact entry in the collection while the live text becomes
            // a finished sentence. In particular, do not remove and re-add it.
            int sentence = live.AppendSentence(original, PendingTranslation);
            live.SetLive(string.Empty, string.Empty);
            _liveEntry = null;
            PendingText = string.Empty;
            PendingTranslation = string.Empty;
            PendingLanguage = language;
            _lastCompletedAtUtc = lastCompletedAtUtc;
            _forceNewBlock = false;
            CopyMessage = string.Empty;
            UpdateHasContent();
            return (live, sentence);
        }

        string pendingText = PendingText;
        SpokenLanguage? pendingLanguage = PendingLanguage;
        string pendingTranslation = PendingTranslation;
        bool hadLive = live is not null;
        if (hadLive)
        {
            RemoveLive();
        }

        (ConversationEntryViewModel Entry, int Sentence) result = AddSentenceToLastBlock(
            language, original, completedAtUtc, _forceNewBlock);
        _lastCompletedAtUtc = lastCompletedAtUtc;
        _forceNewBlock = false;
        PendingText = string.Empty;
        PendingTranslation = string.Empty;
        PendingLanguage = language;
        CopyMessage = string.Empty;

        if (hadLive && pendingText.Length > 0 && pendingLanguage is { } liveLanguage
            && liveLanguage != language)
        {
            // The accepted sentence belongs to another block. Put the words and
            // translation that were being spoken after it, rather than losing them.
            SetPending(liveLanguage, pendingText);
            SetPendingTranslation(pendingTranslation);
        }

        UpdateHasContent();
        return result;
    }

    /// <summary> Makes the next text or sentence start a new block.</summary>
    public void StartNewBlock() => _forceNewBlock = true;

    private string LanguageName(SpokenLanguage language) => language switch
    {
        SpokenLanguage.English => FirstLanguageName,
        SpokenLanguage.Spanish => SecondLanguageName,
        _ => language.ToString(),
    };

    private ConversationEntryViewModel AddFinishedEntry(
        SpokenLanguage language, string original, DateTime completedAtUtc)
    {
        var entry = new ConversationEntryViewModel(language, original, completedAtUtc)
        {
            LanguageLabel = LanguageName(language),
        };
        entry.PropertyChanged += OnEntryPropertyChanged;
        _entries.Add(entry);
        _lastCompletedAtUtc = completedAtUtc;
        PendingTranslation = string.Empty;
        CopyMessage = string.Empty;
        UpdateHasContent();
        return entry;
    }

    private (ConversationEntryViewModel Entry, int Sentence) AddSentenceToLastBlock(
        SpokenLanguage language, string original, DateTime completedAtUtc, bool forceNewBlock)
    {
        ConversationEntryViewModel? last = _entries.Count > 0 ? _entries[^1] : null;
        if (!forceNewBlock
            && last is not null
            && CanJoin(last, language, completedAtUtc))
        {
            int sentence = last.AppendSentence(original);
            CopyMessage = string.Empty;
            UpdateHasContent();
            return (last, sentence);
        }

        ConversationEntryViewModel entry = AddFinishedEntry(language, original, completedAtUtc);
        return (entry, 0);
    }

    private bool CanJoin(ConversationEntryViewModel entry, SpokenLanguage language, DateTime atUtc) =>
        entry.HasSentences
        && entry.Language == language
        && WordCounter.Count(entry.Original) < 100
        && _lastCompletedAtUtc is { } previousCompletedAtUtc
        && atUtc - previousCompletedAtUtc < ParagraphPause;

    /// <summary>Sets the sentence being spoken; a null text becomes "".</summary>
    public void SetPending(SpokenLanguage? language, string? text)
    {
        string pendingText = text ?? string.Empty;
        if (pendingText.Length == 0 || language is null)
        {
            RemoveLive();
            PendingText = string.Empty;
            PendingTranslation = string.Empty;
            PendingLanguage = language;
            UpdateHasContent();
            return;
        }

        SpokenLanguage pendingLanguage = language.Value;
        ConversationEntryViewModel? live = _liveEntry;
        if (live is not null && live.Language == pendingLanguage && !_forceNewBlock)
        {
            // The block choice is deliberately not made again for updates to
            // the same live sentence.
            PendingLanguage = pendingLanguage;
            PendingText = pendingText;
            live.SetLive(pendingText, PendingTranslation);
            UpdateHasContent();
            return;
        }

        string? oldTranslation = PendingTranslation;
        bool keepTranslation = live is not null && live.Language == pendingLanguage;
        RemoveLive();
        PendingLanguage = pendingLanguage;
        PendingText = pendingText;
        PendingTranslation = keepTranslation ? oldTranslation : string.Empty;
        PlaceLive(pendingLanguage, pendingText, PendingTranslation, _forceNewBlock);
        _forceNewBlock = false;
        UpdateHasContent();
    }

    private void PlaceLive(
        SpokenLanguage language, string text, string translation, bool forceNewBlock)
    {
        ConversationEntryViewModel? entry = null;
        DateTime now = _time.GetUtcNow().UtcDateTime;
        if (!forceNewBlock && _entries.Count > 0)
        {
            ConversationEntryViewModel last = _entries[^1];
            if (CanJoin(last, language, now))
            {
                entry = last;
            }
        }

        if (entry is null)
        {
            entry = new ConversationEntryViewModel(language, now)
            {
                LanguageLabel = LanguageName(language),
            };
            entry.PropertyChanged += OnEntryPropertyChanged;
            _entries.Add(entry);
        }

        _liveEntry = entry;
        entry.SetLive(text, translation);
    }

    /// <summary>Sets the pending translation when there is pending original text.</summary>
    public void SetPendingTranslation(string? translation)
    {
        if (PendingText.Length == 0 || _liveEntry is not { } live)
        {
            return;
        }

        PendingTranslation = translation ?? string.Empty;
        live.SetLive(PendingText, PendingTranslation);
    }

    private void RemoveLive()
    {
        if (_liveEntry is not { } live)
        {
            return;
        }

        live.SetLive(string.Empty, string.Empty);
        _liveEntry = null;
        if (!live.HasSentences)
        {
            _entries.Remove(live);
            live.PropertyChanged -= OnEntryPropertyChanged;
        }
    }

    private void IncreaseTextSize()
    {
        TextSize = Math.Min(MaxTextSize, TextSize + TextSizeStep);
        RaiseTextSizeCanExecuteChanged();
    }

    private void DecreaseTextSize()
    {
        TextSize = Math.Max(MinTextSize, TextSize - TextSizeStep);
        RaiseTextSizeCanExecuteChanged();
    }

    private void RaiseTextSizeCanExecuteChanged()
    {
        _largerTextCommand.RaiseCanExecuteChanged();
        _smallerTextCommand.RaiseCanExecuteChanged();
    }

    private void Clear()
    {
        foreach (ConversationEntryViewModel entry in _entries)
        {
            entry.PropertyChanged -= OnEntryPropertyChanged;
        }

        _entries.Clear();
        _lastCompletedAtUtc = null;
        _liveEntry = null;
        _forceNewBlock = false;
        PendingTranslation = string.Empty;
        PendingLanguage = null;
        PendingText = string.Empty;
        IsFollowing = true;
        CopyMessage = string.Empty;
        UpdateHasContent();
    }

    private void UpdateHasContent()
    {
        HasContent = _entries.Count > 0 || _pendingText.Length > 0;
        _clearCommand.RaiseCanExecuteChanged();
        _copyOriginalCommand.RaiseCanExecuteChanged();
        _copyTranslationCommand.RaiseCanExecuteChanged();
        _copyAllCommand.RaiseCanExecuteChanged();
    }

    private bool HasCopyableSentences()
    {
        foreach (ConversationEntryViewModel entry in _entries)
        {
            if (entry.HasSentences)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Re-checks the copy buttons whenever sentence state changes.</summary>
    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversationEntryViewModel.Translation))
        {
            _copyTranslationCommand.RaiseCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(ConversationEntryViewModel.HasSentences))
        {
            _copyOriginalCommand.RaiseCanExecuteChanged();
            _copyTranslationCommand.RaiseCanExecuteChanged();
            _copyAllCommand.RaiseCanExecuteChanged();
        }
    }

    private static bool CanCopyEntry(object? parameter) =>
        parameter is ConversationEntryViewModel { HasSentences: true };

    private static bool CanCopyTranslation(object? parameter) =>
        parameter is ConversationEntryViewModel { HasSentences: true, Translation: not null };

    private void CopyOriginal(object? parameter)
    {
        if (parameter is ConversationEntryViewModel { HasSentences: true } entry)
        {
            CopyToClipboard(entry.Original);
        }
    }

    private void CopyTranslation(object? parameter)
    {
        if (parameter is ConversationEntryViewModel { HasSentences: true, Translation: not null } entry)
        {
            CopyToClipboard(entry.Translation);
        }
    }

    private void CopyAll()
    {
        if (!HasCopyableSentences())
        {
            return;
        }

        // One block per finished sentence group, oldest first:
        // "[HH:mm:ss] Language: original" plus the translation on its own line
        // when there is one and translations are shown. Live-only blocks and
        // all live text are excluded.
        var blocks = new List<string>(_entries.Count);
        foreach (var entry in _entries)
        {
            if (!entry.HasSentences)
            {
                continue;
            }

            var block = new StringBuilder()
                .Append('[').Append(entry.TimeText).Append("] ")
                .Append(entry.LanguageLabel).Append(": ")
                .Append(entry.Original)
                .ToString();
            if (ShowTranslation && entry.Translation is not null)
            {
                block += Environment.NewLine + entry.Translation;
            }

            blocks.Add(block);
        }

        CopyToClipboard(string.Join(Environment.NewLine + Environment.NewLine, blocks));
    }

    private void CopyToClipboard(string text)
    {
        CopyMessage = _clipboard.TrySetText(text) ? CopiedMessage : CopyFailedMessage;
    }
}
