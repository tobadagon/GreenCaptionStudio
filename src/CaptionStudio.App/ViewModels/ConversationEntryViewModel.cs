using System.Globalization;
using System.Linq;
using CaptionStudio.App.Models;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// One block in the large conversation view: the recognized originals plus
/// their translations, or the errors that replaced translations. All members
/// are used from the UI thread only.
/// </summary>
public sealed class ConversationEntryViewModel : ViewModelBase
{
    private readonly List<Sentence> _sentences = new();
    private string _original = string.Empty;
    private string? _translation;
    private string? _error;
    private bool _isWaiting = true;
    private bool _hasSentences;
    private string _liveText = string.Empty;
    private string _liveTranslation = string.Empty;
    private string? _languageLabel;

    public ConversationEntryViewModel(SpokenLanguage language, string original, DateTime completedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(original);
        Language = language;
        Original = original;
        CompletedAtUtc = completedAtUtc;
        _sentences.Add(new Sentence(original, string.Empty));
        HasSentences = true;
    }

    public ConversationEntryViewModel(SpokenLanguage language, DateTime startedAtUtc)
    {
        Language = language;
        CompletedAtUtc = startedAtUtc;
    }

    /// <summary>The language the caller was speaking when the block started.</summary>
    public SpokenLanguage Language { get; }

    /// <summary>All recognized original sentences, joined with one space.</summary>
    public string Original
    {
        get => _original;
        private set
        {
            if (SetProperty(ref _original, value))
            {
                OnPropertyChanged(nameof(LiveTextPart));
            }
        }
    }

    /// <summary>When the block started (UTC).</summary>
    public DateTime CompletedAtUtc { get; }

    /// <summary>The spoken language as shown in the UI ("English" or "Spanish").</summary>
    public string LanguageLabel
    {
        get => _languageLabel ?? Language switch
        {
            SpokenLanguage.English => "English",
            SpokenLanguage.Spanish => "Spanish",
            _ => Language.ToString(),
        };
        init => _languageLabel = value;
    }

    /// <summary>When the block started, as local time HH:mm:ss (invariant culture).</summary>
    public string TimeText =>
        CompletedAtUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>The block translation; null until any sentence has a translation or preview.</summary>
    public string? Translation
    {
        get => _translation;
        private set
        {
            if (SetProperty(ref _translation, value))
            {
                OnPropertyChanged(nameof(LiveTranslationPart));
            }
        }
    }

    /// <summary>The newest error in the block; null when no sentence failed.</summary>
    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    /// <summary>True only while no sentence has a translation, error or preview
    /// and there is no live translation. Sentences that never get a translation
    /// are not waiting.</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        private set
        {
            if (SetProperty(ref _isWaiting, value))
            {
                OnPropertyChanged(nameof(KeepOriginal));
            }
        }
    }

    /// <summary>True when the original must remain visible even in translation-only view.</summary>
    public bool KeepOriginal => IsWaiting
        || (_sentences.Any(sentence => sentence.Untranslated) && Translation is null);

    /// <summary>True when at least one finished sentence belongs to this block.</summary>
    public bool HasSentences
    {
        get => _hasSentences;
        private set => SetProperty(ref _hasSentences, value);
    }

    /// <summary>The original words currently being spoken, without a leading space.</summary>
    public string LiveText
    {
        get => _liveText;
        private set
        {
            if (SetProperty(ref _liveText, value))
            {
                OnPropertyChanged(nameof(LiveTextPart));
            }
        }
    }

    /// <summary>The translation currently being spoken, without a leading space.</summary>
    public string LiveTranslation
    {
        get => _liveTranslation;
        private set
        {
            if (SetProperty(ref _liveTranslation, value))
            {
                OnPropertyChanged(nameof(LiveTranslationPart));
            }
        }
    }

    /// <summary>Live original text with the separator needed after finished text.</summary>
    public string LiveTextPart => LiveText.Length == 0
        ? string.Empty
        : (Original.Length > 0 ? " " : string.Empty) + LiveText;

    /// <summary>Live translation with the separator needed after finished text.</summary>
    public string LiveTranslationPart => LiveTranslation.Length == 0
        ? string.Empty
        : (Translation is not null ? " " : string.Empty) + LiveTranslation;

    /// <summary>Sets the words and translation currently being spoken.</summary>
    public void SetLive(string text, string translation)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(translation);
        LiveText = text;
        LiveTranslation = translation;
        UpdateWaiting();
    }

    /// <summary>Adds a sentence and returns its index in the block.</summary>
    public int AppendSentence(string original, string preview = "")
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(preview);
        _sentences.Add(new Sentence(original, preview));
        Original = string.Join(" ", _sentences.Select(sentence => sentence.Original));
        UpdateSentenceState();
        return _sentences.Count - 1;
    }

    /// <summary>Sets one sentence's translation and clears its error.</summary>
    public void SetTranslation(string translation, int sentence = 0)
    {
        ArgumentNullException.ThrowIfNull(translation);
        _sentences[sentence].Translation = translation;
        _sentences[sentence].Error = null;
        _sentences[sentence].Preview = null;
        UpdateSentenceState();
    }

    /// <summary>Sets one sentence's error and clears its translation.</summary>
    public void SetError(string error, int sentence = 0)
    {
        ArgumentNullException.ThrowIfNull(error);
        _sentences[sentence].Error = error;
        _sentences[sentence].Translation = null;
        _sentences[sentence].Preview = null;
        UpdateSentenceState();
    }

    /// <summary>Marks one sentence as never receiving a translation.</summary>
    public void SetUntranslated(int sentence = 0)
    {
        _sentences[sentence].Untranslated = true;
        _sentences[sentence].Preview = null;
        _sentences[sentence].Translation = null;
        _sentences[sentence].Error = null;
        UpdateSentenceState();
    }

    private void UpdateSentenceState()
    {
        bool hasTranslation = false;
        string? newestError = null;
        var parts = new List<string>(_sentences.Count);

        foreach (Sentence sentence in _sentences)
        {
            bool hasPreview = sentence.Translation is null
                && !string.IsNullOrEmpty(sentence.Preview);
            hasTranslation |= sentence.Translation is not null || hasPreview;
            if (sentence.Error is not null)
            {
                newestError = sentence.Error;
                continue;
            }

            parts.Add(sentence.Untranslated
                ? sentence.Original
                : sentence.Translation ?? (hasPreview ? sentence.Preview! : "…"));
        }

        Translation = hasTranslation ? string.Join(" ", parts) : null;
        Error = newestError;
        HasSentences = _sentences.Count > 0;
        UpdateWaiting();
        OnPropertyChanged(nameof(KeepOriginal));
    }

    private void UpdateWaiting()
    {
        bool allWaiting = _sentences.All(sentence =>
            !sentence.Untranslated && sentence.Translation is null && sentence.Error is null &&
            string.IsNullOrEmpty(sentence.Preview));
        IsWaiting = allWaiting && LiveTranslation.Length == 0;
    }

    private sealed class Sentence
    {
        public Sentence(string original, string preview)
        {
            Original = original;
            Preview = preview;
        }

        public string Original { get; }

        public string? Preview { get; set; }

        public string? Translation { get; set; }

        public string? Error { get; set; }

        public bool Untranslated { get; set; }
    }
}
