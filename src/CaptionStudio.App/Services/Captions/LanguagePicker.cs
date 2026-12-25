using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// How the language picker decides a finished segment.
/// </summary>
public enum LanguageMode
{
    /// <summary>Decide from the words heard and the running guess.</summary>
    Automatic,

    /// <summary>Accept every segment of the English recognizer.</summary>
    English,

    /// <summary>Accept every segment of the Spanish recognizer.</summary>
    Spanish,
}

/// <summary>
/// One finished caption segment and the language decision for it.
/// </summary>
/// <param name="Segment">The finished segment.</param>
/// <param name="Language">The recognizer that produced the segment.</param>
/// <param name="Accepted">Whether the segment was accepted as really spoken in <paramref name="Language"/>.</param>
/// <param name="OwnScore">The segment's own score in its recognizer's language.</param>
/// <param name="OtherScore">The other recognizer's recent evidence at the decision time.</param>
public sealed record LanguageDecision(
    CaptionSegment Segment,
    SpokenLanguage Language,
    bool Accepted,
    int OwnScore,
    int OtherScore);

/// <summary>
/// Decides, for each finished caption segment, which language was really
/// spoken, from the words the recognizers heard. Two recognizers hear the
/// same mixed audio all the time: one expects English, the other Spanish.
/// The one that expects the wrong language writes junk, so a segment is
/// accepted only when its recognizer's language really matches what was
/// heard.
///
/// Each recognizer keeps a running evidence total: the sum of the scores of
/// all the segments it completed plus the score of its current pending text.
/// Whenever the total changes at an observation, the change is stored with
/// the observation time and kept for 60 seconds. Each recognizer also keeps
/// the history of how its pending text grew: one entry per change, the time
/// of the change and the number of words the pending text held. A segment is
/// decided by comparing its own score with the sum of the other recognizer's
/// stored changes within its own window: the window starts when the segment's
/// first word appeared in the history and ends when the segment was
/// completed, widened by half a second on both sides. Every part of a
/// pending text gets its own window, so a completion of the first part can
/// never hand the rest a window that misses the other side's words. The
/// other recognizer's changes outside the window belong to their own
/// sentences and do not count against this one.
///
/// This is pure logic: no clocks, no engines, no threads of its own; every
/// timestamp comes from the caller. Not thread safe.
/// </summary>
public sealed class LanguagePicker
{
    // Evidence older than this is dropped.
    private const int EvidenceLifetimeMs = 60_000;

    // How far back the other recognizer's evidence reaches from the start of
    // a segment's window.
    private const int EvidenceWindowMs = 500;

    // How far past the end of a segment's window the other recognizer's
    // evidence still reaches. The tail covers the words that arrived while
    // the sentence was completing; changes after it belong to the next
    // sentence and must not count against this one.
    private const int CompletionTailMs = 500;

    private readonly Func<string, SpokenLanguage, int> _score;
    private readonly RecognizerEvidence _english;
    private readonly RecognizerEvidence _spanish;

    /// <summary>Initializes a new <see cref="LanguagePicker"/> in automatic mode.</summary>
    public LanguagePicker()
        : this(LanguageWords.Score)
    {
    }

    /// <summary>Initializes a new <see cref="LanguagePicker"/> with a scoring function.</summary>
    internal LanguagePicker(Func<string, SpokenLanguage, int> score)
    {
        _score = score;
        _english = new RecognizerEvidence(SpokenLanguage.English, score);
        _spanish = new RecognizerEvidence(SpokenLanguage.Spanish, score);
        Mode = LanguageMode.Automatic;
    }

    /// <summary>
    /// The language of the last accepted segment; null until one is accepted.
    /// </summary>
    public SpokenLanguage? Current { get; private set; }

    /// <summary>
    /// How segments are decided; the default is <see cref="LanguageMode.Automatic"/>.
    /// Changing the mode does not reset the tracked evidence.
    /// </summary>
    public LanguageMode Mode { get; set; }

    /// <summary>
    /// Processes one step of one recognizer and returns one decision for each
    /// segment it just completed, in order.
    ///
    /// Each completed segment gets its own evidence window, taken from the
    /// recognizer's word-history as it was before this update: the window
    /// starts when the segment's first word appeared (the first entry with
    /// more words than the segments completed before it in this update) and
    /// ends when the segment was completed (the first entry with more words
    /// than this segment and all the earlier ones, or now when the history
    /// holds no such entry). A segment that completes without ever having
    /// been seen as pending text starts and ends now.
    /// </summary>
    /// <param name="recognizer">The recognizer whose step this is.</param>
    /// <param name="update">The step's output; never null.</param>
    /// <param name="nowUtc">The current time (UTC).</param>
    /// <returns>One decision per completed segment, in order.</returns>
    public IReadOnlyList<LanguageDecision> Observe(SpokenLanguage recognizer, SegmenterUpdate update, DateTime nowUtc)
    {
        RecognizerEvidence evidence = recognizer == SpokenLanguage.English ? _english : _spanish;
        RecognizerEvidence other = recognizer == SpokenLanguage.English ? _spanish : _english;

        // Drop evidence older than 60 seconds, from both recognizers.
        evidence.DropOlderThan(nowUtc.AddMilliseconds(-EvidenceLifetimeMs));
        other.DropOlderThan(nowUtc.AddMilliseconds(-EvidenceLifetimeMs));

        // The decisions use the word history as it was before this update.
        List<(DateTime TimeUtc, int Words)> history = evidence.History();

        // Remember the pending text as it was, so the history update below can
        // tell whether this step changed it: Apply replaces it before then.
        string previousPending = evidence.PendingText;

        // Store this step's change to the recognizer's evidence total.
        evidence.Apply(update, nowUtc);

        // Decide each completed segment. Every segment's window covers its
        // own words and only its own words.
        var decisions = new List<LanguageDecision>(update.Completed.Count);
        int before = 0;
        foreach (CaptionSegment segment in update.Completed)
        {
            int words = segment.Text.Split().Length;
            (DateTime start, DateTime end) = WindowFor(history, before, before + words, nowUtc);
            before += words;

            int ownScore = _score(segment.Text, recognizer);
            int otherScore = other.SumDeltasBetween(
                start.AddMilliseconds(-EvidenceWindowMs),
                end.AddMilliseconds(CompletionTailMs));
            bool accepted = Accept(recognizer, ownScore, otherScore);
            if (accepted)
            {
                Current = recognizer;
            }

            decisions.Add(new LanguageDecision(segment, recognizer, accepted, ownScore, otherScore));
        }

        // Record how the pending text grew, after the decisions are made.
        evidence.UpdateHistory(update, nowUtc, previousPending);

        return decisions;
    }

    /// <summary>
    /// The window of one completed segment: from the time its first word
    /// appeared to the time it was completed. <paramref name="from"/> is the
    /// number of words the segments completed before it hold and
    /// <paramref name="upTo"/> the number all of them hold together. The
    /// history is the recognizer's word history before this update.
    /// </summary>
    private static (DateTime Start, DateTime End) WindowFor(
        List<(DateTime TimeUtc, int Words)> history,
        int from,
        int upTo,
        DateTime nowUtc)
    {
        // The start: the first entry with more than `from` words, or now when
        // the history holds no such entry (the segment was never seen pending).
        int startEntry = history.FindIndex(entry => entry.Words > from);
        if (startEntry < 0)
        {
            return (nowUtc, nowUtc);
        }

        DateTime start = history[startEntry].TimeUtc;

        // The end: the first entry with more than `upTo` words; the segment
        // was completed just before that entry grew further, so the end is
        // the time of the entry before it — but never before the start entry.
        // Without such an entry the end is the time of the last entry; with
        // none at all (the segment was never seen pending) it is now.
        int endEntry = history.FindIndex(entry => entry.Words > upTo);
        if (endEntry < 0)
        {
            return (start, history[^1].TimeUtc);
        }

        // The entry just before it — but never before the start entry: when
        // the history holds no entry between the two, the segment was
        // completed without its word count ever being seen, and the window
        // closes at the start.
        DateTime end = endEntry == 0 ? start : history[endEntry - 1].TimeUtc;
        return (start, end < start ? start : end);
    }

    /// <summary>
    /// Clears all tracked evidence and the running guess; the mode stays.
    /// </summary>
    public void Reset()
    {
        _english.Reset();
        _spanish.Reset();
        Current = null;
    }

    private bool Accept(SpokenLanguage recognizer, int ownScore, int otherScore)
    {
        return Mode switch
        {
            LanguageMode.English => recognizer == SpokenLanguage.English,
            LanguageMode.Spanish => recognizer == SpokenLanguage.Spanish,
            LanguageMode.Automatic => ownScore > otherScore
                || (ownScore == otherScore && (Current is null || Current == recognizer)),
            _ => throw new InvalidOperationException("Unknown language mode."),
        };
    }
}

/// <summary>
/// One recognizer's evidence: its running total, its current pending text,
/// the history of how that text grew, and the timestamped changes to its
/// total.
/// </summary>
internal sealed class RecognizerEvidence
{
    private readonly List<(DateTime TimeUtc, int Delta)> _deltas = [];
    private readonly List<(DateTime TimeUtc, int Words)> _history = [];
    private readonly SpokenLanguage _recognizer;
    private readonly Func<string, SpokenLanguage, int> _score;

    internal RecognizerEvidence(
        SpokenLanguage recognizer,
        Func<string, SpokenLanguage, int> score)
    {
        _recognizer = recognizer;
        _score = score;
    }

    /// <summary>The running total: completed segments plus the pending text, scored for this recognizer.</summary>
    internal int TotalScore { get; private set; }

    /// <summary>The current pending text; empty when nothing is pending.</summary>
    internal string PendingText { get; private set; } = string.Empty;

    /// <summary>
    /// A copy of the word history as it is now: one entry per change of the
    /// pending text, the time of the change and the number of words the text
    /// held. The decisions of an update use the copy taken before that update,
    /// so a completion sees the text as it grew up to it.
    /// </summary>
    internal List<(DateTime TimeUtc, int Words)> History() => [.. _history];

    /// <summary>
    /// Adds this step's completed segments and pending text to the total and
    /// stores the change (with its time) when it is not zero.
    /// </summary>
    internal void Apply(SegmenterUpdate update, DateTime nowUtc)
    {
        int oldTotal = TotalScore;
        int total = oldTotal;
        foreach (CaptionSegment segment in update.Completed)
        {
            total += _score(segment.Text, _recognizer);
        }

        total += _score(update.PendingText, _recognizer)
               - _score(PendingText, _recognizer);

        if (total != oldTotal)
        {
            _deltas.Add((nowUtc, total - oldTotal));
            TotalScore = total;
        }

        PendingText = update.PendingText;
    }

    /// <summary>
    /// Records how the pending text grew, after the decisions of the update
    /// are made. <paramref name="previousPending"/> is the pending text as it
    /// was before this update, because <see cref="Apply"/> has already replaced
    /// it. Nothing is recorded while the pending text stays the same and
    /// nothing completes. When the pending text empties, the history is
    /// cleared. When a completion leaves the rest pending, the entries of the
    /// completed words are shifted down by their number so they describe the
    /// rest instead, and the rest is added when it is new. Otherwise the new
    /// pending text is added. An entry is only added when it holds another
    /// word count than the last one, and when the last two entries already
    /// hold the same count, the new one replaces the last entry's time
    /// instead of being added, so the history cannot grow without bound.
    /// </summary>
    internal void UpdateHistory(SegmenterUpdate update, DateTime nowUtc, string previousPending)
    {
        if (update.PendingText.Length == 0)
        {
            // Nothing is pending: there is no growth to remember.
            _history.Clear();
            return;
        }

        if (update.Completed.Count > 0)
        {
            // The completed words leave the pending text. Shift the entries
            // that describe words beyond them down by their number, so they
            // describe the rest instead.
            int completedWords = 0;
            foreach (CaptionSegment segment in update.Completed)
            {
                completedWords += segment.Text.Split().Length;
            }

            for (int i = 0; i < _history.Count; i++)
            {
                _history[i] = (_history[i].TimeUtc, _history[i].Words - completedWords);
            }

            _history.RemoveAll(entry => entry.Words <= 0);

            // The rest was already being spoken; its growth is already there.
            int restWords = update.PendingText.Split().Length;
            if (_history.Count == 0 || _history[^1].Words != restWords)
            {
                RecordGrowth(nowUtc, restWords);
            }

            return;
        }

        if (update.PendingText != previousPending)
        {
            // The pending text changed: record its new size.
            RecordGrowth(nowUtc, update.PendingText.Split().Length);
        }
    }

    /// <summary>
    /// Adds one entry to the history: the time and the number of words. When
    /// the last two entries already hold the same word count, the entry
    /// replaces the last one's time instead of being added.
    /// </summary>
    private void RecordGrowth(DateTime nowUtc, int words)
    {
        if (_history.Count >= 2
            && _history[^1].Words == words
            && _history[^2].Words == words)
        {
            _history[^1] = (nowUtc, words);
            return;
        }

        _history.Add((nowUtc, words));
    }

    /// <summary>
    /// The sum of the stored changes from the first given time up to and
    /// including the second one.
    /// </summary>
    internal int SumDeltasBetween(DateTime fromUtc, DateTime toUtc)
    {
        int sum = 0;
        foreach ((DateTime time, int delta) in _deltas)
        {
            if (time >= fromUtc && time <= toUtc)
            {
                sum += delta;
            }
        }

        return sum;
    }

    /// <summary>Drops the stored changes older than the given time.</summary>
    internal void DropOlderThan(DateTime cutoffUtc)
    {
        _deltas.RemoveAll(entry => entry.TimeUtc < cutoffUtc);
    }

    /// <summary>Clears everything this recognizer tracks.</summary>
    internal void Reset()
    {
        _deltas.Clear();
        _history.Clear();
        TotalScore = 0;
        PendingText = string.Empty;
    }
}