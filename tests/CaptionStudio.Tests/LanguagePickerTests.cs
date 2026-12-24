using System.Globalization;
using System.Text;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="LanguagePicker"/> and <see cref="LanguageWords"/>:
/// the word sets, accent- and case-insensitive scoring, contractions, every
/// rule of the decision, the per-part word-history evidence windows, pending
/// text of the other recognizer, revisions, reset, and two real conversation
/// cases.
/// Every test steps time explicitly with fixed <see cref="DateTime"/> values
/// and hand-built <see cref="SegmenterUpdate"/> objects; nothing ever waits.
/// </summary>
public class LanguagePickerTests
{
    private const string WorkerId = "worker-1";
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    private static CaptionSegment Seg(double seconds, string text) =>
        new(WorkerId, text, At(seconds));

    private static SegmenterUpdate Completed(double seconds, params CaptionSegment[] segments) =>
        new(segments, string.Empty);

    private static SegmenterUpdate CompletedWithRest(double seconds, string rest, params CaptionSegment[] segments) =>
        new(segments, rest);

    private static SegmenterUpdate Pending(string pending) =>
        new([], pending);

    /// <summary>Removes accents and lower cases, the same way the picker looks words up.</summary>
    private static string StripAccents(string word)
    {
        var normalized = word.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(word.Length);
        foreach (char c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------
    // Word sets
    // ---------------------------------------------------------------

    [Fact]
    public void WordSets_DoNotOverlap_AfterAccentRemoval()
    {
        // The recognizers drop accents, so "está" and "esta" are the same
        // word. The sets must not overlap once the accents are removed.
        var englishForms = LanguageWords.English.Select(StripAccents).ToHashSet();
        var spanishForms = LanguageWords.Spanish.Select(StripAccents).ToHashSet();
        Assert.Empty(englishForms.Intersect(spanishForms));
    }

    [Fact]
    public void WordSets_SharedWords_AreInNeitherSet()
    {
        // Words that are common in both languages tell the languages apart
        // not at all, so they are in neither set.
        string[] shared =
        [
            "a", "no", "me", "he", "son", "once", "come", "sin", "red", "pie",
            "van", "has", "solo", "real", "hospital", "doctor", "normal",
        ];
        foreach (string word in shared)
        {
            Assert.False(LanguageWords.English.Contains(word), $"'{word}' must not be in the English set.");
            Assert.False(LanguageWords.Spanish.Contains(word), $"'{word}' must not be in the Spanish set.");
        }
    }

    [Fact]
    public void WordSets_HaveBetween150And250Words()
    {
        Assert.InRange(LanguageWords.English.Count, 150, 250);
        Assert.InRange(LanguageWords.Spanish.Count, 150, 250);
    }

    // ---------------------------------------------------------------
    // Scoring
    // ---------------------------------------------------------------

    [Fact]
    public void Score_IgnoresCaseAndAccents()
    {
        // "está" and "esta" must both count as Spanish; case is ignored too.
        Assert.Equal(1, LanguageWords.Score("está", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("esta", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("ESTÁ", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("Está", SpokenLanguage.Spanish));
        Assert.Equal(-1, LanguageWords.Score("está", SpokenLanguage.English));

        Assert.Equal(1, LanguageWords.Score("adiós", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("adios", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("mañana", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("manana", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("teléfono", SpokenLanguage.Spanish));
        Assert.Equal(1, LanguageWords.Score("telefono", SpokenLanguage.Spanish));
    }

    [Fact]
    public void Score_ContractionsCountAsEnglish()
    {
        Assert.Equal(1, LanguageWords.Score("I'm", SpokenLanguage.English));
        Assert.Equal(1, LanguageWords.Score("don't", SpokenLanguage.English));
        Assert.Equal(2, LanguageWords.Score("I'm don't", SpokenLanguage.English));
        Assert.Equal(1, LanguageWords.Score("I'M", SpokenLanguage.English));
        Assert.Equal(1, LanguageWords.Score("Don't", SpokenLanguage.English));
        Assert.Equal(-1, LanguageWords.Score("I'm", SpokenLanguage.Spanish));
    }

    [Fact]
    public void Score_SplitsOnEverythingThatIsNotALetterOrApostrophe()
    {
        Assert.Equal(0, LanguageWords.Score("", SpokenLanguage.English));
        Assert.Equal(0, LanguageWords.Score("12345", SpokenLanguage.English));
        Assert.Equal(1, LanguageWords.Score("the cat", SpokenLanguage.English));
        Assert.Equal(2, LanguageWords.Score("the, this!", SpokenLanguage.English));
        Assert.Equal(1, LanguageWords.Score("hello-world", SpokenLanguage.English));
        Assert.Equal(0, LanguageWords.Score("zzz", SpokenLanguage.English));
    }

    // ---------------------------------------------------------------
    // Automatic decisions
    // ---------------------------------------------------------------

    [Fact]
    public void Automatic_AcceptsWhenOwnScoreBeatsOtherScore()
    {
        var picker = new LanguagePicker();

        // Spanish evidence: pending "hola" = +1.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola"), At(0.0));

        // English "yes please" = +2 beats the +1.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "yes please")), At(0.2)));
        Assert.True(decision.Accepted);
        Assert.Equal(2, decision.OwnScore);
        Assert.Equal(1, decision.OtherScore);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void Automatic_RefusesWhenOtherScoreBeatsOwnScore()
    {
        var picker = new LanguagePicker();

        // Spanish pending "hola buenas tardes señor" = +3.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola buenas tardes señor"), At(0.0));

        // English "yes" = +1 loses to the +3.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "yes")), At(0.2)));
        Assert.False(decision.Accepted);
        Assert.Equal(1, decision.OwnScore);
        Assert.Equal(3, decision.OtherScore);
        Assert.Null(picker.Current);
    }

    [Fact]
    public void Tie_WithCurrentNull_IsAccepted()
    {
        var picker = new LanguagePicker();
        picker.Observe(SpokenLanguage.Spanish, Pending("hola"), At(0.0));

        // English "yes" = +1 ties the +1; Current is null, so it is accepted.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "yes")), At(0.2)));
        Assert.Equal(1, decision.OwnScore);
        Assert.Equal(1, decision.OtherScore);
        Assert.True(decision.Accepted);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void Tie_WithCurrentEqual_IsAccepted()
    {
        var picker = new LanguagePicker();

        // Accept an English segment first so Current = English.
        picker.Observe(SpokenLanguage.English, Completed(0.0, Seg(0.0, "hello")), At(0.0));
        Assert.Equal(SpokenLanguage.English, picker.Current);

        // Spanish pending "hola" = +1, then English "good" = +1 ties.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola"), At(0.2));
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.4, Seg(0.4, "good")), At(0.4)));
        Assert.Equal(1, decision.OwnScore);
        Assert.Equal(1, decision.OtherScore);
        Assert.True(decision.Accepted);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void Tie_WithCurrentDifferent_IsRefused()
    {
        var picker = new LanguagePicker();

        // Accept a Spanish segment first so Current = Spanish.
        picker.Observe(SpokenLanguage.Spanish, Completed(0.0, Seg(0.0, "hola")), At(0.0));
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);

        // English "good" = +1 ties the Spanish +1, but Current is Spanish.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "good")), At(0.2)));
        Assert.Equal(1, decision.OwnScore);
        Assert.Equal(1, decision.OtherScore);
        Assert.False(decision.Accepted);
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);
    }

    // ---------------------------------------------------------------
    // Forced modes
    // ---------------------------------------------------------------

    [Fact]
    public void ForcedEnglish_AcceptsEveryEnglishSegment_RefusesEverySpanishOne()
    {
        var picker = new LanguagePicker { Mode = LanguageMode.English };

        // A strong Spanish segment is refused: the mode is English.
        LanguageDecision spanish = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(0.0, Seg(0.0, "hola buenas tardes")), At(0.0)));
        Assert.False(spanish.Accepted);
        Assert.Null(picker.Current);

        // A worthless English segment is accepted: the mode is English.
        LanguageDecision english = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "zzz")), At(0.2)));
        Assert.True(english.Accepted);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void ForcedSpanish_AcceptsEverySpanishSegment_RefusesEveryEnglishOne()
    {
        var picker = new LanguagePicker { Mode = LanguageMode.Spanish };

        // A strong English segment is refused: the mode is Spanish.
        LanguageDecision english = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.0, Seg(0.0, "hello there")), At(0.0)));
        Assert.False(english.Accepted);
        Assert.Null(picker.Current);

        // A worthless Spanish segment is accepted: the mode is Spanish.
        LanguageDecision spanish = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(0.2, Seg(0.2, "zzz")), At(0.2)));
        Assert.True(spanish.Accepted);
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);
    }

    // ---------------------------------------------------------------
    // Reset
    // ---------------------------------------------------------------

    [Fact]
    public void Reset_ClearsEvidenceAndCurrent_ModeStays()
    {
        var picker = new LanguagePicker();

        // Build evidence and a Current: Spanish "hola buenas tardes" = +3 is
        // accepted; English "hello" = +1 is then refused by that evidence.
        picker.Observe(SpokenLanguage.Spanish, Completed(0.0, Seg(0.0, "hola buenas tardes")), At(0.0));
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);
        Assert.False(Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "hello")), At(0.2))).Accepted);

        picker.Reset();
        Assert.Null(picker.Current);
        Assert.Equal(LanguageMode.Automatic, picker.Mode);

        // The evidence is gone: "hello" = +1 now beats nothing (0).
        LanguageDecision accepted = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.4, Seg(0.4, "hello")), At(0.4)));
        Assert.True(accepted.Accepted);
        Assert.Equal(0, accepted.OtherScore);
        Assert.Equal(SpokenLanguage.English, picker.Current);

        // The mode survives a Reset.
        picker.Mode = LanguageMode.Spanish;
        picker.Reset();
        Assert.Equal(LanguageMode.Spanish, picker.Mode);
    }

    // ---------------------------------------------------------------
    // The evidence window: half a second on both sides of the
    // segment's own words
    // ---------------------------------------------------------------

    [Fact]
    public void Evidence_OlderThanTheWindow_DoesNotCount()
    {
        var picker = new LanguagePicker();

        // The other person's long Spanish sentence completes at t = 0.
        picker.Observe(
            SpokenLanguage.Spanish,
            Completed(0.0, Seg(0.0, "Buenas tardes señor doctor la cita es muy importante para mi madre y mi padre")),
            At(0.0));

        // A short English "Yes, please." completes 0.6 s later. The Spanish
        // evidence is now older than the 0.5 s window and must not count.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.6, Seg(0.6, "Yes, please.")), At(0.6)));
        Assert.Equal(2, decision.OwnScore);
        Assert.Equal(0, decision.OtherScore);
        Assert.True(decision.Accepted);
    }

    [Fact]
    public void Evidence_InsideTheWindow_Counts()
    {
        var picker = new LanguagePicker();

        // The same long Spanish sentence, but only 0.4 s before the segment.
        picker.Observe(
            SpokenLanguage.Spanish,
            Completed(0.0, Seg(0.0, "Buenas tardes señor doctor la cita es muy importante para mi madre y mi padre")),
            At(0.0));

        // "Yes, please." = +2 loses to the +10 inside the window.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.4, Seg(0.4, "Yes, please.")), At(0.4)));
        Assert.Equal(2, decision.OwnScore);
        Assert.Equal(10, decision.OtherScore);
        Assert.False(decision.Accepted);
    }

    // ---------------------------------------------------------------
    // Pending text and revisions
    // ---------------------------------------------------------------

    [Fact]
    public void OtherRecognizersPendingText_CountsBeforeItCompletes()
    {
        var picker = new LanguagePicker();

        // The Spanish recognizer has pending text but has completed nothing.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola buenas tardes señor"), At(0.0));

        // The English recognizer completes a weak segment; the Spanish
        // pending text counts as evidence even though it never completed.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.2, Seg(0.2, "yes")), At(0.2)));
        Assert.Equal(1, decision.OwnScore);
        Assert.Equal(3, decision.OtherScore);
        Assert.False(decision.Accepted);
    }

    [Fact]
    public void PendingRevision_ThatLowersTheScore_LowersTheTotal()
    {
        var picker = new LanguagePicker();

        // English pending "good morning" = +2.
        picker.Observe(SpokenLanguage.English, Pending("good morning"), At(0.0));

        // A revision adds a Spanish word, lowering the English total by 1.
        picker.Observe(SpokenLanguage.English, Pending("good morning hola"), At(0.1));

        // The Spanish recognizer completes "muy bien" = +2. The English
        // evidence now totals +1 (not +2): the revision is reflected.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(0.2, Seg(0.2, "muy bien")), At(0.2)));
        Assert.Equal(2, decision.OwnScore);
        Assert.Equal(1, decision.OtherScore);
        Assert.True(decision.Accepted);
    }

    [Fact]
    public void SeveralSegmentsInOneUpdate_ShareTheSameStartTime()
    {
        var picker = new LanguagePicker();

        // Spanish pending "hola" = +1 at t = 0.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola"), At(0.0));

        // Two English segments complete in one update; neither was ever
        // seen pending, so both windows collapse to the completion time
        // and both see the same OtherScore.
        IReadOnlyList<LanguageDecision> decisions = picker.Observe(
            SpokenLanguage.English,
            new SegmenterUpdate([Seg(0.2, "yes please"), Seg(0.2, "thank you")], string.Empty),
            At(0.2));
        Assert.Equal(2, decisions.Count);
        Assert.Equal(2, decisions[0].OwnScore);
        Assert.Equal(2, decisions[1].OwnScore);
        Assert.Equal(1, decisions[0].OtherScore);
        Assert.Equal(1, decisions[1].OtherScore);
        Assert.True(decisions[0].Accepted);
        Assert.True(decisions[1].Accepted);
    }

    // ---------------------------------------------------------------
    // Evidence expiry
    // ---------------------------------------------------------------

    [Fact]
    public void Evidence_OlderThanSixtySeconds_IsDropped()
    {
        var picker = new LanguagePicker();

        // Spanish evidence at t = 0 (pending, so nothing is accepted and
        // Current stays null) and English pending text at t = 0.1.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola buenas"), At(0.0));
        picker.Observe(SpokenLanguage.English, Pending("hello"), At(0.1));

        // At t = 100 the English pending text completes. The evidence from
        // t = 0 is older than 60 seconds and is dropped, so the other
        // recognizer contributes nothing: "zzz" (0) ties 0 and is accepted
        // because Current is null. Without the drop it would lose to +2.
        LanguageDecision decision = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(100.0, Seg(100.0, "zzz")), At(100.0)));
        Assert.Equal(0, decision.OwnScore);
        Assert.Equal(0, decision.OtherScore);
        Assert.True(decision.Accepted);
    }

    // ---------------------------------------------------------------
    // Real conversation cases
    // ---------------------------------------------------------------

    [Fact]
    public void RealCase_EnglishSpoken_SpanishJunkRefused_EnglishSentenceAccepted()
    {
        const string englishSentence =
            "Good morning. this is Daniel Brooks calling about my appointment on Thursday";
        const string spanishJunk =
            "Desde este año, Brox Collins, my apoy Mentals Day Thriller.";

        var picker = new LanguagePicker();

        // The English recognizer is mid-sentence; the Spanish recognizer
        // writes junk and completes it. The junk is refused: the English
        // pending sentence (+10) outweighs it (+1).
        picker.Observe(SpokenLanguage.English, Pending(englishSentence), At(0.0));
        LanguageDecision junk = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(0.2, Seg(0.2, spanishJunk)), At(0.2)));
        Assert.False(junk.Accepted);
        Assert.Equal(1, junk.OwnScore);
        Assert.Equal(10, junk.OtherScore);

        // Then the English sentence completes and is accepted: its own
        // +10 beats the junk's +1, which is still inside the sentence's
        // window (its only history entry is at t = 0, widened by 0.5 s).
        LanguageDecision english = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.4, Seg(0.4, englishSentence)), At(0.4)));
        Assert.True(english.Accepted);
        Assert.Equal(10, english.OwnScore);
        Assert.Equal(1, english.OtherScore);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void RealCase_SpanishSpoken_EnglishJunkRefused_SpanishSentenceAccepted()
    {
        const string spanishSentence = "La farmacia cierra a las 8 y la receta esta lista";

        var picker = new LanguagePicker();

        // The English recognizer writes junk ("Buenas tardes." scores -2 for
        // English) and is refused.
        LanguageDecision junk = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.0, Seg(0.0, "Buenas tardes.")), At(0.0)));
        Assert.False(junk.Accepted);
        Assert.Equal(-2, junk.OwnScore);
        Assert.Equal(0, junk.OtherScore);

        // The Spanish recognizer completes the real sentence: la, farmacia,
        // cierra, las, y, la, receta, esta (unaccented "está"), lista = +9.
        // It is accepted; the English junk's -2 only strengthens the decision.
        LanguageDecision spanish = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(0.2, Seg(0.2, spanishSentence)), At(0.2)));
        Assert.True(spanish.Accepted);
        Assert.Equal(9, spanish.OwnScore);
        Assert.Equal(-2, spanish.OtherScore);
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);
    }

    // ---------------------------------------------------------------
    // Quick answers: a part's window is derived from the word history,
    // so an answer that starts after the window's end belongs to its
    // own sentence and does not refuse the earlier quick answer.
    // ---------------------------------------------------------------

    [Fact]
    public void QuickAnswer_SpanishStartingAfterTheTail_DoesNotRefuseTheEnglishYes()
    {
        var picker = new LanguagePicker();

        // "Yes." is pending at t = 2.0 and never changes again, so the
        // only English history entry is (2.0, 1).
        picker.Observe(SpokenLanguage.English, Pending("Yes."), At(2.0));

        // The Spanish answer starts at 2.6 — after the window's end — and
        // grows word by word: "Muy" +1, "bien" +1, "es" +1. ("cual" and
        // "su" are in neither word set.)
        picker.Observe(SpokenLanguage.Spanish, Pending("Muy"), At(2.6));
        picker.Observe(SpokenLanguage.Spanish, Pending("Muy bien"), At(3.0));
        picker.Observe(SpokenLanguage.Spanish, Pending("Muy bien, cual es"), At(3.4));

        // "Yes." completes at 3.5, a full second after the Spanish answer
        // started. Its window is [1.5, 2.5] — the single history entry at
        // 2.0, widened by 0.5 s — the Spanish changes are all later, and
        // the +1 is accepted.
        LanguageDecision yes = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(3.5, Seg(3.5, "Yes.")), At(3.5)));
        Assert.Equal(1, yes.OwnScore);
        Assert.Equal(0, yes.OtherScore);
        Assert.True(yes.Accepted);

        // The Spanish sentence completes later and is accepted too: its
        // window [2.1, 3.9] holds no English change — the "Yes." completion
        // at 3.5 changed the English total by 0, because its score was
        // already counted while it was pending.
        LanguageDecision answer = Assert.Single(
            picker.Observe(
                SpokenLanguage.Spanish,
                Completed(5.0, Seg(5.0, "Muy bien, cual es su numero")),
                At(5.0)));
        Assert.Equal(4, answer.OwnScore);
        Assert.Equal(0, answer.OtherScore);
        Assert.True(answer.Accepted);
        Assert.Equal(SpokenLanguage.Spanish, picker.Current);
    }

    [Fact]
    public void QuickAnswer_EnglishStartingAfterTheTail_DoesNotRefuseTheSpanishSi()
    {
        var picker = new LanguagePicker();

        // The same quick answer with the languages swapped: "Sí." is
        // pending at t = 2.0 on the Spanish recognizer, so its only
        // history entry is (2.0, 1) and the window ends at 2.5.
        picker.Observe(SpokenLanguage.Spanish, Pending("Si."), At(2.0));

        // The English answer starts at 2.6 and grows: "Hello" +1, "how"
        // +1, "are" +1, all after the window's end.
        picker.Observe(SpokenLanguage.English, Pending("Hello"), At(2.6));
        picker.Observe(SpokenLanguage.English, Pending("Hello, how"), At(3.0));
        picker.Observe(SpokenLanguage.English, Pending("Hello, how are"), At(3.4));

        // "Si." completes at 3.5: its window [1.5, 2.5] holds no English
        // evidence, so its +1 is accepted.
        LanguageDecision si = Assert.Single(
            picker.Observe(SpokenLanguage.Spanish, Completed(3.5, Seg(3.5, "Si.")), At(3.5)));
        Assert.Equal(1, si.OwnScore);
        Assert.Equal(0, si.OtherScore);
        Assert.True(si.Accepted);

        // The English sentence completes later and is accepted too: its
        // window [2.1, 3.9] holds no Spanish evidence — the "Si."
        // completion at 3.5 changed the Spanish total by 0, because its
        // score was already counted while it was pending.
        LanguageDecision answer = Assert.Single(
            picker.Observe(
                SpokenLanguage.English,
                Completed(5.0, Seg(5.0, "Hello, how are you")),
                At(5.0)));
        Assert.Equal(4, answer.OwnScore);
        Assert.Equal(0, answer.OtherScore);
        Assert.True(answer.Accepted);
        Assert.Equal(SpokenLanguage.English, picker.Current);
    }

    [Fact]
    public void OtherEvidence_ExactlyAtTheTailEnd_Counts_AtPointSixSecondsDoesNot()
    {
        var picker = new LanguagePicker();

        // "Yes." is pending at t = 0 and never changes: the only English
        // history entry is (0, 1), so the window is [-0.5, 0.5].
        picker.Observe(SpokenLanguage.English, Pending("Yes."), At(0.0));

        // The Spanish evidence arrives at exactly the window's end (0.5)
        // and counts.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola"), At(0.5));

        // The completion happens at 0.6, but the window is fixed by the
        // word history: the Spanish +1 at 0.5 is still inside it.
        LanguageDecision atTheEdge = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(0.6, Seg(0.6, "Yes.")), At(0.6)));
        Assert.Equal(1, atTheEdge.OtherScore);

        // A new English sentence starts at 1.2: its window [0.7, 1.7]
        // comes from the history entry (1.2, 1), widened by 0.5 s.
        picker.Observe(SpokenLanguage.English, Pending("Hello"), At(1.2));

        // The Spanish evidence arrives at 1.8 and does not count: it is
        // past the window's end and belongs to the next sentence.
        picker.Observe(SpokenLanguage.Spanish, Pending("hola adios"), At(1.8));

        LanguageDecision pastTheEdge = Assert.Single(
            picker.Observe(SpokenLanguage.English, Completed(1.9, Seg(1.9, "Hello")), At(1.9)));
        Assert.Equal(0, pastTheEdge.OtherScore);
    }

    // ---------------------------------------------------------------
    // Word-history windows: every part of a pending text gets its own
    // window, taken from the recognizer's history of how its pending text
    // grew, so a completion of the first part can never hand the rest a
    // window that misses the other side's words.
    // ---------------------------------------------------------------

    [Fact]
    public void GrowingJunk_IsRefusedAgainstGrowingWords()
    {
        // English grows one word at a time every 0.3 s from 2.0: "Do you
        // have any pain in your back or your legs". Spanish junk grows the
        // same way: "Sí. por la mañana en". Spanish completes "Sí." at 4.5
        // with the rest pending, and the rest at 4.8; both are refused,
        // because each part's window covers only its own words and the
        // other side's words keep growing through them.
        var picker = new LanguagePicker();

        string[] englishWords = "Do you have any pain in your back or your legs".Split(' ');
        string[] junkWords = "Sí. por la mañana en".Split(' ');

        for (int i = 0; i <= 10; i++)
        {
            double t = 2.0 + 0.3 * i;
            string english = string.Join(' ', englishWords.Take(i + 1));
            picker.Observe(SpokenLanguage.English, Pending(english), At(t));

            string junk = string.Join(' ', junkWords.Take(Math.Min(i + 1, junkWords.Length)));
            picker.Observe(SpokenLanguage.Spanish, Pending(junk), At(t));
        }

        // Spanish completes "Sí." at 4.5. Its window starts at 2.0 (when its
        // first word appeared) and ends at 2.0 (the entry before the one
        // where the text grew past one word), widened by 0.5 s: within it
        // the English evidence grew by 2, against the part's own score of 1:
        // refused.
        var firstPart = picker.Observe(
            SpokenLanguage.Spanish, CompletedWithRest(4.5, "por la mañana en", Seg(4.5, "Sí.")), At(4.5));
        Assert.Equal(SpokenLanguage.Spanish, firstPart.Single().Language);
        Assert.False(firstPart.Single().Accepted);
        Assert.Equal(1, firstPart.Single().OwnScore);
        Assert.Equal(2, firstPart.Single().OtherScore);

        // The rest completes at 4.8. Its window starts at 2.3 — when its
        // first word appeared, not when the first part completed — and ends
        // at 3.2, widened by 0.5 s: within it the English evidence grew by
        // 6, against the rest's own score of 4: refused.
        var rest = picker.Observe(
            SpokenLanguage.Spanish, CompletedWithRest(4.8, string.Empty, Seg(4.8, "por la mañana en")), At(4.8));
        Assert.Equal(SpokenLanguage.Spanish, rest.Single().Language);
        Assert.False(rest.Single().Accepted);
        Assert.Equal(4, rest.Single().OwnScore);
        Assert.Equal(6, rest.Single().OtherScore);
    }

    [Fact]
    public void TwoSegmentsInOneUpdate_EachGetsItsOwnWindow()
    {
        // Spanish junk grows one word at a time from 2.0 to its five words
        // at 3.2, then stays. English speaks through the same period. One
        // update at 4.8 completes both parts; each part's window covers only
        // its own words, so the two decisions see different amounts of the
        // other recognizer's evidence.
        var picker = new LanguagePicker();

        string[] junkWords = "Sí. por la mañana en".Split(' ');
        for (int i = 0; i < junkWords.Length; i++)
        {
            picker.Observe(SpokenLanguage.Spanish, Pending(string.Join(' ', junkWords.Take(i + 1))), At(2.0 + 0.3 * i));
        }

        // The English evidence: +2 at 2.2, then +2 at 3.0 and +1 at 3.4.
        picker.Observe(SpokenLanguage.English, Pending("Hello how"), At(2.2));
        picker.Observe(SpokenLanguage.English, Pending("Hello how are you"), At(3.0));
        picker.Observe(SpokenLanguage.English, Pending("Hello how are you yes"), At(3.4));

        var decisions = picker.Observe(
            SpokenLanguage.Spanish,
            Completed(4.8, Seg(4.8, "Sí."), Seg(4.8, "por la mañana en")),
            At(4.8));

        Assert.Equal(2, decisions.Count);

        // The first part's window is [1.5, 2.5]: it holds the English +2 at
        // 2.2 only. Its own score is 1: refused.
        Assert.Equal("Sí.", decisions[0].Segment.Text);
        Assert.Equal(1, decisions[0].OwnScore);
        Assert.Equal(2, decisions[0].OtherScore);
        Assert.False(decisions[0].Accepted);

        // The rest's window is [1.8, 3.7]: it holds the English +2 at 2.2,
        // the +2 at 3.0 and the +1 at 3.4. Its own score is 4: refused.
        Assert.Equal("por la mañana en", decisions[1].Segment.Text);
        Assert.Equal(4, decisions[1].OwnScore);
        Assert.Equal(5, decisions[1].OtherScore);
        Assert.False(decisions[1].Accepted);
    }

    [Fact]
    public void RestAfterCompletion_UsesItsOwnWordsStart()
    {
        // Spanish junk grows one word at a time from 2.0; English speaks
        // through the same period and then falls silent. At 3.0 the first
        // part completes, leaving the rest pending. The rest completes at
        // 3.5: its window starts when its first word appeared (2.3), not
        // when the first part completed — had it started at the completion,
        // it would have missed the English words at 2.0 and 2.3 and the rest
        // would have been accepted.
        var picker = new LanguagePicker();

        picker.Observe(SpokenLanguage.English, Pending("Hello"), At(2.0));
        picker.Observe(SpokenLanguage.English, Pending("Hello how"), At(2.3));
        picker.Observe(SpokenLanguage.English, Pending("Hello how are"), At(2.6));

        picker.Observe(SpokenLanguage.Spanish, Pending("Sí."), At(2.0));
        picker.Observe(SpokenLanguage.Spanish, Pending("Sí. por"), At(2.3));
        picker.Observe(SpokenLanguage.Spanish, Pending("Sí. por la"), At(2.6));

        // The first part completes at 3.0: its window [1.5, 2.5] holds the
        // English +1 at 2.0 and the +1 at 2.3, against its own score of 1:
        // refused.
        var first = picker.Observe(
            SpokenLanguage.Spanish, CompletedWithRest(3.0, "por la", Seg(3.0, "Sí.")), At(3.0));
        Assert.False(first.Single().Accepted);
        Assert.Equal(1, first.Single().OwnScore);
        Assert.Equal(2, first.Single().OtherScore);

        // The rest completes at 3.5. Its window starts at 2.3 and ends at
        // 2.6, widened by 0.5 s: within it the English evidence grew by 3,
        // against the rest's own score of 2: refused.
        var rest = picker.Observe(
            SpokenLanguage.Spanish, Completed(3.5, Seg(3.5, "por la")), At(3.5));
        Assert.False(rest.Single().Accepted);
        Assert.Equal(2, rest.Single().OwnScore);
        Assert.Equal(3, rest.Single().OtherScore);
    }
}