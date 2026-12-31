using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="ConversationTracker"/>: two recognizer workers,
/// each with a pending text, feeding one conversation view. The tracker is
/// pure logic — no processes, no timers, no UI, no files.
/// </summary>
public class ConversationTrackerTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    // The conversation texts of the picker's real cases (LanguagePickerTests):
    // the English sentence scores +10 for English, the Spanish junk +1 for
    // Spanish (refused against the English evidence), the Spanish sentence
    // +9 for Spanish, and the English junk "Buenas tardes." -2 for English.
    private const string EnglishSentence =
        "Good morning. this is Daniel Brooks calling about my appointment on Thursday";

    private const string SpanishJunk =
        "Desde este año, Brox Collins, my apoy Mentals Day Thriller.";

    private const string SpanishSentence =
        "La farmacia cierra a las 8 y la receta esta lista";

    private const string EnglishJunk = "Buenas tardes.";

    // Text in neither language's word set: it scores 0 for both, so two
    // recognizers holding it tie and the tie rules decide the pending label.
    private const string NeutralText = "zzz qqq";

    private static CaptionSnapshot Snap(SpokenLanguage language, double seconds, string text)
    {
        var worker = language == SpokenLanguage.English
            ? ConversationTracker.EnglishWorkerId
            : ConversationTracker.SpanishWorkerId;
        return new CaptionSnapshot(worker, text, At(seconds));
    }

    [Fact]
    public void Start_AutomaticModeByDefault()
    {
        var tracker = new ConversationTracker();
        Assert.Equal(LanguageMode.Automatic, tracker.Mode);
    }

    [Fact]
    public void EnglishSpoken_FirstSnapshotWithinOneSecond_IsOldText()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The first snapshot arrives 0.5 s after the start: at most one
        // second, so it is text already on screen. It goes to StartAfter:
        // nothing is accepted, nothing is pending, and the picker sees
        // nothing (the whole sentence became the completed tail).
        var update = tracker.Process(
            SpokenLanguage.English,
            Snap(SpokenLanguage.English, 0.5, EnglishSentence));

        Assert.Empty(update.Accepted);
        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    [Fact]
    public void EnglishSpoken_FirstSnapshotAfterOneSecond_IsProcessed()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The first snapshot arrives 1.5 s after the start: later than the
        // one-second limit, so it is new speech and is processed. The whole
        // sentence is pending; the tick 1.6 s later completes it by idleness.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var update = tracker.Tick(At(3.1));

        // The internal "morning." boundary matured first, so the tick
        // completes "Good morning." and the remainder stays pending.
        var sentence = Assert.Single(update.Accepted);
        Assert.Equal("Good morning.", sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.English, sentence.Language);
        Assert.Equal(At(3.1), sentence.Segment.CompletedAtUtc);
        Assert.Equal(SpokenLanguage.English, update.PendingLanguage);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", update.PendingText);
    }

    [Fact]
    public void EnglishSpoken_CompletesAfterIdleTime()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // Processed 1.5 s after the start (later than the one-second limit),
        // so the whole sentence is pending.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));

        // The "morning." boundary matures 1.0 s after it was first seen, so
        // the tick at 3.1 s completes "Good morning." first; the remainder
        // stays pending.
        var first = tracker.Tick(At(3.1));
        Assert.Equal("Good morning.", Assert.Single(first.Accepted).Segment.Text);

        // The remainder goes idle 1.5 s later and completes by idleness.
        var second = tracker.Tick(At(4.7));
        var sentence = Assert.Single(second.Accepted);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.English, sentence.Language);
        Assert.Equal(ConversationTracker.EnglishWorkerId, sentence.Segment.WorkerId);
        Assert.Equal(At(4.7), sentence.Segment.CompletedAtUtc);
        Assert.Null(second.PendingLanguage);
        Assert.Equal(string.Empty, second.PendingText);
    }

    [Fact]
    public void SpanishSpoken_SpanishSentenceAcceptedWithScore()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The Spanish sentence has no sentence-ending punctuation, so there
        // is no boundary: the whole pending text completes by idleness.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, SpanishSentence));
        var update = tracker.Tick(At(3.1));

        var sentence = Assert.Single(update.Accepted);
        Assert.Equal(SpanishSentence, sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, sentence.Language);
        Assert.Equal(ConversationTracker.SpanishWorkerId, sentence.Segment.WorkerId);
        Assert.Equal(At(3.1), sentence.Segment.CompletedAtUtc);
        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    [Fact]
    public void WorkerIds_AreStampedOnAcceptedSegments()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // English speaks and completes by its matured boundary.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var english = tracker.Tick(At(3.1));
        var englishSentence = Assert.Single(english.Accepted);
        Assert.Equal(ConversationTracker.EnglishWorkerId, englishSentence.Segment.WorkerId);
        Assert.Equal(SpokenLanguage.English, englishSentence.Language);

        // Spanish speaks after the English completion and completes by
        // idleness; its segment carries the Spanish worker id. The English
        // remainder also completes in this tick and is accepted: the history
        // entry for its 10-word first part is (1.5, 10), so its window runs
        // from 1.0 to 2.0 and holds no Spanish evidence (Spanish starts at
        // 3.2) — so the Spanish decision is picked out by language.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 3.2, SpanishSentence));
        var spanish = tracker.Tick(At(4.8));
        var spanishSentence = spanish.Accepted.Single(d => d.Language == SpokenLanguage.Spanish);
        Assert.Equal(ConversationTracker.SpanishWorkerId, spanishSentence.Segment.WorkerId);
        Assert.Equal(SpokenLanguage.Spanish, spanishSentence.Language);
    }

    [Fact]
    public void RealCall_EnglishSpoken_SpanishJunkRefused()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The English side speaks first; its sentence is pending.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));

        // The Spanish worker produces junk. It stays pending until the tick at
        // 3.6 s, where it completes by idleness (3.6 - 2.0 = 1.6 s >= 1.5 s)
        // and is refused: its own score (+1) is beaten by the English pending
        // sentence (+10), whose single history entry at 1.5 s falls inside
        // the junk's window (its 1-word start at 1.5, widened by 0.5 s).
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.0, SpanishJunk));
        var junk = tracker.Tick(At(3.6));

        // At 3.6 s the English "Good morning." boundary (first seen at 1.5 s,
        // matured at 2.5 s) completes and is accepted: its window runs from
        // 1.0 to 2.0 (its 2-word count is still the only history entry by
        // then), and the junk's +1 at 2.0 s is inside it but loses to the
        // boundary's +2. The boundary check runs before the idle check, so
        // only this boundary completes: the English remainder stays pending.
        Assert.Single(junk.Accepted);
        Assert.Equal("Good morning.", junk.Accepted[0].Segment.Text);
        Assert.Equal(SpokenLanguage.English, junk.Accepted[0].Language);

        // The English remainder is still pending; the junk was refused, so
        // nothing of it is pending or accepted.
        Assert.Equal(SpokenLanguage.English, junk.PendingLanguage);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", junk.PendingText);
    }

    [Fact]
    public void RealCall_SpanishSpoken_EnglishJunkRefused()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The Spanish side speaks first: a real Spanish sentence, pending.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, SpanishSentence));

        // The English worker produces junk. It completes at once and is
        // refused: its own-language score is -2, below zero, while the
        // Spanish sentence (+9) is the real speech.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 2.7, EnglishJunk));
        var junk = tracker.Tick(At(4.3));

        // The Spanish sentence completes by idleness at 4.3 s and is
        // accepted; the English junk (-2) is refused.
        var sentence = Assert.Single(junk.Accepted);
        Assert.Equal(SpanishSentence, sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, sentence.Language);

        // After the junk is refused its pending is gone; the Spanish
        // completion emptied the Spanish pending, so the tracker is idle.
        Assert.Null(junk.PendingLanguage);
        Assert.Equal(string.Empty, junk.PendingText);
    }

    [Fact]
    public void TwoSpeakers_AreKeptSeparateUntilEachIdleThenCompletedInOrder()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // English starts first and completes its "morning." boundary at 3.1 s
        // while nothing else is pending. No Spanish evidence exists yet, so
        // the +2 completion is accepted outright (own +2 beats other 0).
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var tick1 = tracker.Tick(At(3.1));
        Assert.Equal("Good morning.", Assert.Single(tick1.Accepted).Segment.Text);
        Assert.Equal(SpokenLanguage.English, tick1.Accepted[0].Language);

        // The English remainder is still pending; the tracker shows it.
        Assert.Equal(SpokenLanguage.English, tick1.PendingLanguage);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", tick1.PendingText);

        // The remainder goes idle 0.1 s later and completes on its own,
        // before any Spanish evidence exists: its +8 beats the other
        // side's 0, so it is accepted.
        var tick2 = tracker.Tick(At(3.2));
        var remainder = Assert.Single(tick2.Accepted);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", remainder.Segment.Text);
        Assert.Equal(SpokenLanguage.English, remainder.Language);
        Assert.Null(tick2.PendingLanguage);

        // Spanish now starts; its sentence has no boundary, so it completes
        // by idleness 1.5 s later, its +9 beating the English side's 0.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 3.3, SpanishSentence));
        var tick3 = tracker.Tick(At(4.8));
        var spanish = Assert.Single(tick3.Accepted);
        Assert.Equal(SpanishSentence, spanish.Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, spanish.Language);
        Assert.Null(tick3.PendingLanguage);
    }

    [Fact]
    public void OldTextBeforeStart_IsAlignedToTailAndOnlyNewWordsComplete()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The first snapshot arrives 0.5 s after the start: old text. Its
        // 12 words become the completed tail (AlignmentWords is 12, so the
        // whole sentence is the tail); nothing is pending and the picker
        // sees nothing.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 0.5, EnglishSentence));

        // A later snapshot adds new words after the old text. The segmenter
        // aligns the tail against the snapshot, finds the new text after the
        // last old word, and only those new words become pending.
        var update = tracker.Process(
            SpokenLanguage.English,
            Snap(SpokenLanguage.English, 1.5, EnglishSentence + " and my sister"));
        Assert.Empty(update.Accepted);
        Assert.Equal(SpokenLanguage.English, update.PendingLanguage);
        Assert.Equal("and my sister", update.PendingText);

        // The new words go idle and complete; the old text is never redelivered.
        var completed = tracker.Tick(At(3.1));
        var sentence = Assert.Single(completed.Accepted);
        Assert.Equal("and my sister", sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.English, sentence.Language);
        Assert.Null(completed.PendingLanguage);
    }

    // ---------- Modes ----------

    [Fact]
    public void ForcedEnglish_RefusesTheSpanishRecognizersSegments()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));
        tracker.Mode = LanguageMode.English;

        // A Spanish sentence on the Spanish recognizer: forced English mode
        // accepts only the English recognizer's segments, so this one is
        // refused outright — nothing is accepted and nothing crosses
        // languages in forced mode.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, SpanishSentence));
        var update = tracker.Tick(At(3.1));

        Assert.Empty(update.Accepted);
        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    [Fact]
    public void ForcedSpanish_RefusesTheEnglishRecognizersSegments()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));
        tracker.Mode = LanguageMode.Spanish;

        // An English sentence on the English recognizer: forced Spanish mode
        // accepts only the Spanish recognizer's segments, so this one is
        // refused outright.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var update = tracker.Tick(At(3.1));

        Assert.Empty(update.Accepted);
        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    [Fact]
    public void ModeSwitch_ChangesPendingLabelOnlyOnTheNextStep()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // Both sides speak in automatic mode: the English sentence scores
        // +10 and the Spanish +9, and neither side completes by 2.0 s, so
        // the higher-scoring English text carries the label.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.6, SpanishSentence));
        var before = tracker.Tick(At(2.0));
        Assert.Empty(before.Accepted);
        Assert.Equal(SpokenLanguage.English, before.PendingLanguage);
        Assert.Equal(EnglishSentence, before.PendingText);

        // Switch to forced Spanish before the English boundary matures at
        // 2.5 s: the pending texts are untouched by the switch itself, but
        // the next step labels the pending with the forced language's own
        // text.
        tracker.Mode = LanguageMode.Spanish;
        var after = tracker.Tick(At(2.4));
        Assert.Empty(after.Accepted);
        Assert.Equal(SpokenLanguage.Spanish, after.PendingLanguage);
        Assert.Equal(SpanishSentence, after.PendingText);
    }

    // ---------- ChooseAutomatic rules ----------

    [Fact]
    public void ChooseAutomatic_HigherScoreWins_EvenWithoutIdleCompletion()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // Both sides speak at once; the English text scores +10, the Spanish
        // +9. Neither boundary has matured and neither side is idle at 2.4 s,
        // so nothing completes: the tracker reports the higher-scoring
        // pending by score alone.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, SpanishSentence));
        var update = tracker.Tick(At(2.4));

        Assert.Empty(update.Accepted);
        Assert.Equal(SpokenLanguage.English, update.PendingLanguage);
        Assert.Equal(EnglishSentence, update.PendingText);
    }

    [Fact]
    public void ChooseAutomatic_Tie_UsesCurrentLanguage()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // First a real Spanish sentence is accepted, which makes Spanish the
        // picker's current language.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, SpanishSentence));
        tracker.Tick(At(3.1));

        // Now both sides hold neutral text that scores 0 for both languages:
        // an exact tie, so the current language (Spanish) decides the label.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 3.2, NeutralText));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 3.2, NeutralText));
        var update = tracker.Tick(At(4.0));

        Assert.Empty(update.Accepted);
        Assert.Equal(SpokenLanguage.Spanish, update.PendingLanguage);
        Assert.Equal(NeutralText, update.PendingText);
    }

    [Fact]
    public void ChooseAutomatic_TieWithoutCurrent_PrefersEnglish()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // Two equal scores (0 for both) and no accepted segment yet, so the
        // current language is null: the English side wins the tie.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, NeutralText));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, NeutralText));
        var update = tracker.Tick(At(2.0));

        Assert.Empty(update.Accepted);
        Assert.Equal(SpokenLanguage.English, update.PendingLanguage);
        Assert.Equal(NeutralText, update.PendingText);
    }

    [Fact]
    public void ChooseAutomatic_EmptyVsNonEmpty_OverrideWithNonNegativeScore()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // One side empty, the other with a non-empty pending that scores 0 or
        // higher: the non-empty side wins the pending label.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, "Good morning."));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, ""));
        var update = tracker.Tick(At(2.0));

        Assert.Equal(SpokenLanguage.English, update.PendingLanguage);
        Assert.Equal("Good morning.", update.PendingText);
    }

    [Fact]
    public void ChooseAutomatic_EmptyVsNegativeScore_KeepsEmpty()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // One side empty; the other's pending scores below zero (the English
        // junk scores -2 for English), so the empty side keeps the label and
        // the chosen text is empty: no pending language, empty text.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishJunk));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, ""));
        var update = tracker.Tick(At(2.0));

        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    // ---------- Lifecycle ----------

    [Fact]
    public void Start_AgainClearsEverythingButMode()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        tracker.Tick(At(2.0));

        tracker.Mode = LanguageMode.Spanish;
        tracker.Start(At(3.0));

        // Mode survives the restart; pending state is cleared.
        Assert.Equal(LanguageMode.Spanish, tracker.Mode);
        var update = tracker.Tick(At(3.1));
        Assert.Empty(update.Accepted);
        Assert.Null(update.PendingLanguage);
        Assert.Equal(string.Empty, update.PendingText);
    }

    [Fact]
    public void Process_BeforeStart_ThrowsInvalidOperationException()
    {
        var tracker = new ConversationTracker();
        var ex = Assert.Throws<InvalidOperationException>(() =>
            tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 0.5, EnglishSentence)));
        Assert.Equal("Start must be called before Process or Tick.", ex.Message);
    }

    [Fact]
    public void Tick_BeforeStart_ThrowsInvalidOperationException()
    {
        var tracker = new ConversationTracker();
        var ex = Assert.Throws<InvalidOperationException>(() => tracker.Tick(At(0.5)));
        Assert.Equal("Start must be called before Process or Tick.", ex.Message);
    }

    [Fact]
    public void EachSpokenSentence_IsReturnedExactlyOnce()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The English side speaks a sentence; its "morning." boundary
        // completes "Good morning." at 3.1 s.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var first = tracker.Tick(At(3.1));
        Assert.Equal("Good morning.", Assert.Single(first.Accepted).Segment.Text);

        // The engine revises the text, adding new words after the completed
        // ones. The segmenter aligns against the completed tail: the new
        // pending is the whole text after the tail (the remainder plus the
        // new words), and it completes as one segment once it goes idle.
        tracker.Process(
            SpokenLanguage.English,
            Snap(SpokenLanguage.English, 3.0, EnglishSentence + " for my mother"));
        var second = tracker.Tick(At(4.6));
        Assert.Equal(
            "this is Daniel Brooks calling about my appointment on Thursday for my mother",
            Assert.Single(second.Accepted).Segment.Text);

        // Nothing comes back a second time.
        var third = tracker.Tick(At(6.0));
        Assert.Empty(third.Accepted);
    }

    // ---------- Quick answers ----------

    [Fact]
    public void QuickAnswer_SpanishAnswerAfterTheYes_BothAcceptedInOrder()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // "Yes." is pending on the English recognizer at 1.5 s. It has one
        // word, so its boundary can never mature (MinWordsAfter is 3): it
        // completes by idleness, 1.5 s after 1.5, at the tick at 3.0 s.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, "Yes."));

        // The Spanish answer starts 0.6 s later — after the English
        // decision window ends — and grows word by word.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.1, "Muy"));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.2, "Muy bien"));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.3, "Muy bien, cual"));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.4, "Muy bien, cual es"));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.5, "Muy bien, cual es su"));
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 2.6, "Muy bien, cual es su numero"));

        // A tick every 0.1 s. "Yes." completes at 3.0 s: its window
        // [1.0, 2.0] comes from its single history entry (1.5, 1), widened
        // by 0.5 s — so none of the Spanish words count against it and the
        // +1 is accepted. The Spanish answer completes by idleness at 4.1 s;
        // its window [1.6, 3.1] holds no English evidence (the "Yes."
        // completion changed the English total by 0), so its +4 is accepted
        // too — English first, in order.
        var accepted = new List<AcceptedSentence>();
        for (int tenth = 27; tenth <= 45; tenth++)
        {
            accepted.AddRange(tracker.Tick(At(tenth / 10.0)).Accepted);
        }

        Assert.Equal(2, accepted.Count);
        Assert.Equal("Yes.", accepted[0].Segment.Text);
        Assert.Equal(SpokenLanguage.English, accepted[0].Language);
        Assert.Equal("Muy bien, cual es su numero", accepted[1].Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, accepted[1].Language);
    }

    [Fact]
    public void QuickAnswer_SpanishSentenceAfterTheEnglishCompletion_BothAcceptedEnglishFirst()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));

        // The English sentence is pending at 1.5 s; its "morning." boundary
        // matures and completes "Good morning." at the tick at 3.1 s. The
        // rest stays pending and the history entry (1.5, 10) already
        // describes it, so nothing new is recorded.
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 1.5, EnglishSentence));
        var first = tracker.Tick(At(3.1));
        Assert.Equal("Good morning.", Assert.Single(first.Accepted).Segment.Text);

        // The Spanish answer starts at 3.2 s, while the English rest is pending.
        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 3.2, SpanishSentence));

        // At 4.8 s the English rest goes idle and completes. Its window
        // [1.0, 2.0] comes from the history entry (1.5, 10), widened by
        // 0.5 s: it holds no Spanish evidence (Spanish starts at 3.2), so
        // the rest is accepted. The Spanish sentence completes by idleness
        // in the same tick; its window [2.7, 3.7] comes from its history
        // entry (3.2, 11) and holds no English evidence (the two completions
        // changed the English total by 0), so it is accepted too — English
        // first.
        var second = tracker.Tick(At(4.8));
        Assert.Equal(2, second.Accepted.Count);
        Assert.Equal("this is Daniel Brooks calling about my appointment on Thursday", second.Accepted[0].Segment.Text);
        Assert.Equal(SpokenLanguage.English, second.Accepted[0].Language);
        Assert.Equal(SpanishSentence, second.Accepted[1].Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, second.Accepted[1].Language);
    }

    [Fact]
    public void CustomScorer_PortugueseSentenceAcceptedAndFirstRecognizersJunkRefused()
    {
        const string portugueseSentence =
            "Bom dia, eu gostaria de mudar a minha consulta, por favor";
        const string portugueseJunk =
            "Você pode me dizer o seu nome e o seu número de telefone";

        var tracker = new ConversationTracker(new LanguageScorer("en", "pt"));
        tracker.Start(At(0));

        tracker.Process(SpokenLanguage.Spanish, Snap(SpokenLanguage.Spanish, 1.5, portugueseSentence));
        tracker.Process(SpokenLanguage.English, Snap(SpokenLanguage.English, 2.7, portugueseJunk));

        var update = tracker.Tick(At(4.3));

        var sentence = Assert.Single(update.Accepted);
        Assert.Equal(portugueseSentence, sentence.Segment.Text);
        Assert.Equal(SpokenLanguage.Spanish, sentence.Language);
        Assert.Equal(ConversationTracker.SpanishWorkerId, sentence.Segment.WorkerId);
    }

    [Theory]
    [InlineData(LanguageMode.English, SpokenLanguage.English)]
    [InlineData(LanguageMode.Spanish, SpokenLanguage.Spanish)]
    public void NullScorer_ForcedModeAcceptsOnlyChosenRecognizer(
        LanguageMode mode,
        SpokenLanguage chosen)
    {
        var tracker = new ConversationTracker(scorer: null);
        tracker.Start(At(0));
        tracker.Mode = mode;
        SpokenLanguage other = chosen == SpokenLanguage.English
            ? SpokenLanguage.Spanish
            : SpokenLanguage.English;

        tracker.Process(chosen, Snap(chosen, 1.5, NeutralText));
        tracker.Process(other, Snap(other, 1.5, NeutralText));

        var update = tracker.Tick(At(3.1));

        var sentence = Assert.Single(update.Accepted);
        Assert.Equal(chosen, sentence.Language);
    }

    [Fact]
    public void LongEnglishWithoutPunctuation_AllPartsAreAcceptedAsEnglish()
    {
        var tracker = new ConversationTracker();
        tracker.Start(At(0));
        string[] words = LanguageWords.English
            .OrderBy(word => word, StringComparer.Ordinal)
            .Take(120)
            .ToArray();
        Assert.Equal(120, words.Length);

        var accepted = new List<AcceptedSentence>();
        var spoken = new List<string>();
        for (int i = 0; i < words.Length; i++)
        {
            spoken.Add(words[i]);
            double seconds = 1.5 + i * 0.05;
            ConversationUpdate english = tracker.Process(
                SpokenLanguage.English,
                Snap(SpokenLanguage.English, seconds, string.Join(" ", spoken)));
            accepted.AddRange(english.Accepted);

            ConversationUpdate spanish = tracker.Process(
                SpokenLanguage.Spanish,
                Snap(SpokenLanguage.Spanish, seconds, string.Empty));
            accepted.AddRange(spanish.Accepted);
        }

        accepted.AddRange(tracker.Tick(At(9.1)).Accepted);

        Assert.All(accepted, part => Assert.Equal(SpokenLanguage.English, part.Language));
        Assert.Equal(
            words,
            accepted.SelectMany(part => part.Segment.Text.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries)).ToArray());
    }
}