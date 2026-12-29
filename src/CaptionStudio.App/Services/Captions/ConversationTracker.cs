using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// One finished caption sentence that the language picker accepted as really
/// spoken, together with the language of the recognizer that produced it.
/// </summary>
/// <param name="Segment">The finished segment.</param>
/// <param name="Language">The recognizer whose language the segment was accepted as.</param>
/// <param name="WillTranslate">False when no translation will follow.</param>
public sealed record AcceptedSentence(
    CaptionSegment Segment,
    SpokenLanguage Language,
    bool WillTranslate = true);

/// <summary>
/// What a <see cref="ConversationTracker"/> step returns: the sentences
/// accepted in this step, in the order they were decided, and the sentence
/// being spoken right now.
/// </summary>
/// <param name="Accepted">The accepted sentences of this step, in decision order; empty when none was accepted.</param>
/// <param name="PendingLanguage">The language of the pending text; null when nothing is pending.</param>
/// <param name="PendingText">The sentence being spoken; empty when nothing is pending.</param>
public sealed record ConversationUpdate(
    IReadOnlyList<AcceptedSentence> Accepted,
    SpokenLanguage? PendingLanguage,
    string PendingText);

/// <summary>
/// Turns the raw text of the two recognizers into one conversation: the
/// accepted sentences in order, and the sentence being spoken. Both
/// recognizers hear the same mixed audio all the time; one expects English,
/// the other Spanish. The one that expects the wrong language writes junk,
/// so a sentence is accepted only when the language picker decides its
/// recognizer's language really matches what was heard.
///
/// Each recognizer has its own <see cref="CaptionSegmenter"/> and its own
/// latest pending text. A first snapshot that arrives at most one second
/// after <see cref="Start"/> is text that was already on screen: it is handed
/// to the segmenter's <c>StartAfter</c> and nothing is accepted from it. Every
/// other step is fed to the segmenter and then to the shared
/// <see cref="LanguagePicker"/>, which decides each finished segment. The
/// pending text shown is the one the current <see cref="Mode"/> picks.
///
/// This is pure logic: no timers, no threads, no UI, no files, no processes.
/// The caller passes the time. Not thread safe.
/// </summary>
public sealed class ConversationTracker
{
    /// <summary>The worker id the English segmenter stamps on its segments.</summary>
    public const string EnglishWorkerId = "english";

    /// <summary>The worker id the Spanish segmenter stamps on its segments.</summary>
    public const string SpanishWorkerId = "spanish";

    // The first snapshot of a recognizer is old text when it arrives at most
    // this long after the start.
    private static readonly TimeSpan OldTextLimit = TimeSpan.FromSeconds(1.0);

    private readonly CaptionSegmenter _english;
    private readonly CaptionSegmenter _spanish;
    private readonly LanguagePicker _picker;
    private readonly Func<string, SpokenLanguage, int> _score;

    // The latest pending text of each recognizer.
    private string _englishPending = string.Empty;
    private string _spanishPending = string.Empty;

    // When the conversation started, and whether it has started at all.
    private DateTime _startUtc;
    private bool _started;

    // Whether each recognizer has already delivered its first snapshot.
    private bool _englishFirstSeen;
    private bool _spanishFirstSeen;

    /// <summary>
    /// Initializes the tracker with one segmenter per language.
    /// </summary>
    /// <param name="options">Timing and size tuning for both segmenters; null uses the defaults.</param>
    public ConversationTracker(SegmenterOptions? options = null)
    {
        _english = new CaptionSegmenter(EnglishWorkerId, options);
        _spanish = new CaptionSegmenter(SpanishWorkerId, options);
        _score = LanguageWords.Score;
        _picker = new LanguagePicker();
    }

    /// <summary>
    /// Initializes the tracker with a custom language scorer.
    /// </summary>
    /// <param name="scorer">The scorer for the first and second languages; null scores every text as zero.</param>
    /// <param name="options">Timing and size tuning for both segmenters; null uses the defaults.</param>
    internal ConversationTracker(LanguageScorer? scorer, SegmenterOptions? options = null)
    {
        _english = new CaptionSegmenter(EnglishWorkerId, options);
        _spanish = new CaptionSegmenter(SpanishWorkerId, options);
        _score = (text, language) => scorer is null
            ? 0
            : scorer.Score(text, language == SpokenLanguage.English);
        _picker = new LanguagePicker(_score);
    }

    /// <summary>
    /// How finished segments are decided; passed to the picker. It may change
    /// at any time and changes nothing that was already returned. The default
    /// is <see cref="LanguageMode.Automatic"/>.
    /// </summary>
    public LanguageMode Mode
    {
        get => _picker.Mode;
        set => _picker.Mode = value;
    }

    /// <summary>
    /// Starts a new conversation: resets both segmenters and the picker (the
    /// mode stays), clears the pending text, and remembers <paramref name="nowUtc"/>
    /// as the start. The first snapshot of each recognizer that arrives at most
    /// one second after this is treated as text already on screen.
    /// </summary>
    /// <param name="nowUtc">The start time (UTC).</param>
    public void Start(DateTime nowUtc)
    {
        _english.Reset();
        _spanish.Reset();
        _picker.Reset(); // keeps the mode

        _englishPending = string.Empty;
        _spanishPending = string.Empty;
        _englishFirstSeen = false;
        _spanishFirstSeen = false;
        _startUtc = nowUtc;
        _started = true;
    }

    /// <summary>
    /// Feeds one raw snapshot of one recognizer in and returns what was
    /// accepted and what is pending now.
    ///
    /// The first snapshot of a recognizer, when it arrives at most one second
    /// after <see cref="Start"/>, is text that was already on screen: it is
    /// handed to the segmenter's <c>StartAfter</c>, nothing is accepted and
    /// nothing is observed by the picker. Any other snapshot is processed
    /// normally and its update is observed by the picker.
    /// </summary>
    /// <param name="recognizer">The recognizer whose text this is.</param>
    /// <param name="snapshot">The engine's full visible text for that recognizer right now.</param>
    /// <returns>The sentences accepted in this step and the pending text.</returns>
    /// <exception cref="InvalidOperationException">Called before <see cref="Start"/>.</exception>
    public ConversationUpdate Process(SpokenLanguage recognizer, CaptionSnapshot snapshot)
    {
        EnsureStarted();

        CaptionSegmenter segmenter = recognizer == SpokenLanguage.English ? _english : _spanish;
        bool first = MarkFirstSeen(recognizer);

        // The first snapshot of a recognizer, at most one second after the
        // start, is text already on screen: hand it to StartAfter, accept nothing.
        if (first && snapshot.ObservedAtUtc - _startUtc <= OldTextLimit)
        {
            segmenter.StartAfter(snapshot);
            RememberPending(recognizer, string.Empty);
            return BuildUpdate([]);
        }

        SegmenterUpdate update = segmenter.Process(snapshot);
        RememberPending(recognizer, update.PendingText);
        return BuildUpdate(Collect(recognizer, update, snapshot.ObservedAtUtc));
    }

    /// <summary>
    /// Re-evaluates both segmenters without a new snapshot, because snapshots
    /// only arrive when the text changes. A boundary maturing or the pending
    /// text going idle would otherwise wait for the next change. English is
    /// observed before Spanish.
    /// </summary>
    /// <param name="nowUtc">The current time (UTC).</param>
    /// <returns>The sentences accepted in this tick and the pending text.</returns>
    /// <exception cref="InvalidOperationException">Called before <see cref="Start"/>.</exception>
    public ConversationUpdate Tick(DateTime nowUtc)
    {
        EnsureStarted();

        List<AcceptedSentence> accepted = [];

        SegmenterUpdate englishUpdate = _english.Tick(nowUtc);
        RememberPending(SpokenLanguage.English, englishUpdate.PendingText);
        accepted.AddRange(Collect(SpokenLanguage.English, englishUpdate, nowUtc));

        SegmenterUpdate spanishUpdate = _spanish.Tick(nowUtc);
        RememberPending(SpokenLanguage.Spanish, spanishUpdate.PendingText);
        accepted.AddRange(Collect(SpokenLanguage.Spanish, spanishUpdate, nowUtc));

        return BuildUpdate(accepted);
    }

    private void EnsureStarted()
    {
        if (!_started)
        {
            throw new InvalidOperationException("Start must be called before Process or Tick.");
        }
    }

    private bool MarkFirstSeen(SpokenLanguage recognizer)
    {
        if (recognizer == SpokenLanguage.English)
        {
            bool first = !_englishFirstSeen;
            _englishFirstSeen = true;
            return first;
        }

        bool firstSpanish = !_spanishFirstSeen;
        _spanishFirstSeen = true;
        return firstSpanish;
    }

    private void RememberPending(SpokenLanguage recognizer, string pending)
    {
        if (recognizer == SpokenLanguage.English)
        {
            _englishPending = pending;
        }
        else
        {
            _spanishPending = pending;
        }
    }

    /// <summary>
    /// Observes one recognizer's step with the picker and returns the accepted
    /// decisions as <see cref="AcceptedSentence"/>s, in the order they were decided.
    /// </summary>
    private IReadOnlyList<AcceptedSentence> Collect(SpokenLanguage recognizer, SegmenterUpdate update, DateTime nowUtc)
    {
        IReadOnlyList<LanguageDecision> decisions = _picker.Observe(recognizer, update, nowUtc);
        List<AcceptedSentence> accepted = [];
        foreach (LanguageDecision decision in decisions)
        {
            if (decision.Accepted)
            {
                accepted.Add(new AcceptedSentence(decision.Segment, decision.Language));
            }
        }

        return accepted;
    }

    private ConversationUpdate BuildUpdate(IReadOnlyList<AcceptedSentence> accepted)
    {
        (SpokenLanguage language, string text) = ChoosePending();
        return text.Length == 0
            ? new ConversationUpdate(accepted, null, string.Empty)
            : new ConversationUpdate(accepted, language, text);
    }

    /// <summary>
    /// Picks the pending text to show, according to the current mode.
    /// </summary>
    private (SpokenLanguage Language, string Text) ChoosePending()
    {
        return Mode switch
        {
            LanguageMode.English => (SpokenLanguage.English, _englishPending),
            LanguageMode.Spanish => (SpokenLanguage.Spanish, _spanishPending),
            _ => ChooseAutomatic(),
        };
    }

    /// <summary>
    /// Automatic pending text: the one with the higher score for its own
    /// language; on a tie the picker's current language; if that is null, the
    /// English one when it is not empty, else the Spanish one. An empty
    /// pending text never wins over a non-empty one whose score is 0 or higher.
    /// </summary>
    private (SpokenLanguage Language, string Text) ChooseAutomatic()
    {
        int englishScore = _score(_englishPending, SpokenLanguage.English);
        int spanishScore = _score(_spanishPending, SpokenLanguage.Spanish);

        // An empty text never beats a non-empty one that scores 0 or more.
        if (_englishPending.Length == 0 && _spanishPending.Length > 0 && spanishScore >= 0)
        {
            return (SpokenLanguage.Spanish, _spanishPending);
        }

        if (_spanishPending.Length == 0 && _englishPending.Length > 0 && englishScore >= 0)
        {
            return (SpokenLanguage.English, _englishPending);
        }

        if (englishScore != spanishScore)
        {
            return englishScore > spanishScore
                ? (SpokenLanguage.English, _englishPending)
                : (SpokenLanguage.Spanish, _spanishPending);
        }

        // Tie: the picker's current language decides.
        SpokenLanguage? current = _picker.Current;
        if (current.HasValue)
        {
            return current.Value == SpokenLanguage.English
                ? (SpokenLanguage.English, _englishPending)
                : (SpokenLanguage.Spanish, _spanishPending);
        }

        // No current language: the English one if it is not empty, else the Spanish one.
        return _englishPending.Length > 0
            ? (SpokenLanguage.English, _englishPending)
            : (SpokenLanguage.Spanish, _spanishPending);
    }
}