using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="CaptionSegmenter"/>: completed segments delivered
/// exactly once, pending text, boundary stability, the idle rule, alignment
/// against revised snapshots and odd input. Every test steps time explicitly
/// with fixed <see cref="DateTime"/> values and <see cref="CaptionSegmenter.Tick"/>
/// calls; nothing ever waits.
/// </summary>
public class CaptionSegmenterTests
{
    private const string WorkerId = "worker-1";
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    private static CaptionSnapshot Snap(double seconds, string text) =>
        new(WorkerId, text, At(seconds));

    private static List<string> WordsOf(IEnumerable<CaptionSegment> segments) =>
        segments.SelectMany(s => s.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToList();

    private static string[] SplitWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string[] DistinctWords(int count) =>
        Enumerable.Range(0, count).Select(i => $"word{i}").ToArray();

    private static void TickUntil(DateTime end, double stepSeconds, CaptionSegmenter segmenter,
        List<CaptionSegment> completed)
    {
        for (double t = 0; t <= (end - Start).TotalSeconds; t += stepSeconds)
        {
            completed.AddRange(segmenter.Tick(At(t)).Completed);
        }
    }

    [Fact]
    public void GoodMorningExample_EveryWordDeliveredExactlyOnce()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        var completed = new List<CaptionSegment>();

        // Step the engine's growing caption in 0.3 s snapshots. The third
        // element is the pending text expected after that step.
        var steps = new (double Seconds, string Text, string Pending)[]
        {
            (0.0, "Good", "Good"),
            (0.3, "Good morning.", "Good morning."),
            (0.6, "Good morning. How", "Good morning. How"),
            (0.9, "Good morning. How are", "Good morning. How are"),
            (1.2, "Good morning. How are you", "Good morning. How are you"),
            (1.5, "Good morning. How are you today", "How are you today"),
            (1.8, "Good morning. How are you today?", "How are you today?"),
        };
        foreach ((double seconds, string text, string pending) in steps)
        {
            SegmenterUpdate update = segmenter.Process(Snap(seconds, text));
            completed.AddRange(update.Completed);
            Assert.Equal(pending, update.PendingText);
        }

        // The boundary "morning." matured at 1.5 s (first seen 0.3 s, three
        // or more words after it, one second stable): the first segment.
        Assert.Equal("Good morning.", Assert.Single(completed).Text);
        Assert.Equal(At(1.5), completed[0].CompletedAtUtc);
        Assert.Equal(WorkerId, completed[0].WorkerId);

        // The rest has no qualifying boundary; the idle rule completes it.
        Assert.Empty(segmenter.Tick(At(3.2)).Completed);
        SegmenterUpdate rest = segmenter.Tick(At(3.4));
        Assert.Equal("How are you today?", Assert.Single(rest.Completed).Text);
        Assert.Equal(At(3.4), rest.Completed[0].CompletedAtUtc);
        Assert.Empty(rest.PendingText);

        // Every word of the caption arrived exactly once, in order.
        Assert.Equal(
            ["Good", "morning.", "How", "are", "you", "today?"],
            WordsOf(completed.Concat(rest.Completed)));
    }

    [Fact]
    public void EarlyFullStopThatVanishes_IsNeverCompleted()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // A full stop appears with enough words after it to qualify...
        SegmenterUpdate first = segmenter.Process(Snap(0.0, "Hello there friend. And how are you"));
        Assert.Empty(first.Completed);

        // ...but vanishes before the one-second stability window closes.
        SegmenterUpdate gone = segmenter.Process(Snap(1.0, "Hello there friend"));
        Assert.Empty(gone.Completed);
        Assert.Equal("Hello there friend", gone.PendingText);

        // More text arrives; the vanished boundary must not come back.
        segmenter.Process(Snap(1.3, "Hello there friend you"));
        Assert.Empty(segmenter.Tick(At(2.7)).Completed);

        // Nothing was ever completed: the early full stop never matured.
        Assert.Empty(first.Completed);
        Assert.Empty(gone.Completed);
    }

    [Fact]
    public void RevisionOfThreeThirty_DoesNotRepeatOrSplit()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "3.30" has its dot inside the word: not a boundary.
        segmenter.Process(Snap(0.0, "The meeting starts at 3.30"));
        segmenter.Process(Snap(0.6, "The meeting starts at 3:30"));
        segmenter.Process(Snap(0.9, "The meeting starts at 3:30 sharp"));

        // Nothing completed while the text was still changing...
        Assert.Empty(segmenter.Tick(At(2.0)).Completed);

        // ...and the idle rule delivers the whole revision once, as "3:30".
        SegmenterUpdate done = segmenter.Tick(At(2.5));
        CaptionSegment segment = Assert.Single(done.Completed);
        Assert.Equal("The meeting starts at 3:30 sharp", segment.Text);
        Assert.DoesNotContain("3.30", segment.Text);
        Assert.Empty(done.PendingText);
    }

    [Fact]
    public void IdleRule_CompletesAllPendingText()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "Just talking without any punctuation"));

        // Not yet idle at 1.4 s, idle exactly at 1.5 s.
        Assert.Empty(segmenter.Tick(At(1.4)).Completed);
        SegmenterUpdate done = segmenter.Tick(At(1.5));
        CaptionSegment segment = Assert.Single(done.Completed);
        Assert.Equal("Just talking without any punctuation", segment.Text);
        Assert.Equal(At(1.5), segment.CompletedAtUtc);
        Assert.Empty(segmenter.Tick(At(3.0)).Completed);
    }

    [Fact]
    public void LineBreak_BoundaryCompletesPreviousLine()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "First line here\nSecond line"));
        segmenter.Process(Snap(0.3, "First line here\nSecond line continues further"));

        // The break before "Second" is a boundary after "here"; it matures
        // at 1.0 s with five words after it.
        SegmenterUpdate done = segmenter.Process(Snap(1.0, "First line here\nSecond line continues further along"));
        CaptionSegment segment = Assert.Single(done.Completed);
        Assert.Equal("First line here", segment.Text);
        Assert.Equal(At(1.0), segment.CompletedAtUtc);
        Assert.Equal("Second line continues further along", done.PendingText);
    }

    [Fact]
    public void Abbreviation_Dra_IsNotASentenceBoundary()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "Dra. Pérez García"));
        segmenter.Process(Snap(0.3, "Dra. Pérez García talked about"));

        // "Dra." is a known abbreviation: no boundary, no completion while
        // the text changes...
        Assert.Empty(segmenter.Tick(At(1.0)).Completed);

        // ...the idle rule delivers the whole name once, undivided.
        SegmenterUpdate done = segmenter.Tick(At(1.9));
        CaptionSegment segment = Assert.Single(done.Completed);
        Assert.Equal("Dra. Pérez García talked about", segment.Text);
        Assert.Equal(At(1.9), segment.CompletedAtUtc);
    }

    [Fact]
    public void OldLinesScrolledOff_NewTextIsTreatedAsAllNew()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "Hello everybody"));

        // Idle completes the first line; its words are now the tail.
        SegmenterUpdate first = segmenter.Tick(At(1.6));
        Assert.Equal("Hello everybody", Assert.Single(first.Completed).Text);

        // The screen scrolls: the old line is gone and the new text shares
        // nothing with it. The whole snapshot is new, not a revision.
        SegmenterUpdate scrolled = segmenter.Process(Snap(1.9, "And now some new words appear here"));
        Assert.Empty(scrolled.Completed);
        Assert.Equal("And now some new words appear here", scrolled.PendingText);

        segmenter.Process(Snap(2.2, "And now some new words appear here today"));
        SegmenterUpdate rest = segmenter.Tick(At(3.8));
        Assert.Equal("And now some new words appear here today", Assert.Single(rest.Completed).Text);

        // The completed words were never delivered twice.
        Assert.Equal(
            ["Hello", "everybody", "And", "now", "some", "new", "words", "appear", "here", "today"],
            WordsOf(first.Completed.Concat(rest.Completed)));
    }

    [Fact]
    public void ClearedScreen_DeliversPendingTextOnceAndStaysEmpty()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "Some pending text here"));

        // The screen clears: the pending text is delivered now, not lost.
        SegmenterUpdate cleared = segmenter.Process(Snap(0.3, ""));
        CaptionSegment segment = Assert.Single(cleared.Completed);
        Assert.Equal("Some pending text here", segment.Text);
        Assert.Equal(At(0.3), segment.CompletedAtUtc);
        Assert.Empty(cleared.PendingText);

        // Further empty snapshots complete nothing more.
        Assert.Empty(segmenter.Process(Snap(0.6, "")).Completed);
        Assert.Empty(segmenter.Tick(At(3.0)).Completed);
    }

    [Fact]
    public void ShortReply_DeliveredTwice_WhenMinWordsAfterIsOne()
    {
        var segmenter = new CaptionSegmenter(WorkerId, new SegmenterOptions { MinWordsAfter = 1 });
        var completed = new List<CaptionSegment>();

        // "Sí." then "Sí." on a new line: each is a short reply that must
        // be delivered on its own.
        completed.AddRange(segmenter.Process(Snap(0.0, "Sí.")).Completed);
        completed.AddRange(segmenter.Process(Snap(0.3, "Sí.\nSí.")).Completed);

        // The first matures at 1.0 s (seen at 0.0 s, one word after it).
        SegmenterUpdate first = segmenter.Tick(At(1.0));
        completed.AddRange(first.Completed);
        Assert.Equal("Sí.", Assert.Single(first.Completed).Text);
        Assert.Equal(At(1.0), first.Completed[0].CompletedAtUtc);
        Assert.Equal("Sí.", first.PendingText);

        // More text arrives; the second "Sí." keeps its own boundary and
        // matures inside the 1.3 s snapshot (seen at 0.3 s), so that
        // Process call already delivers it.
        completed.AddRange(segmenter.Process(Snap(1.3, "Sí.\nSí.\nMore text now")).Completed);
        completed.AddRange(segmenter.Process(Snap(1.6, "Sí.\nSí.\nMore text now friend")).Completed);
        SegmenterUpdate second = segmenter.Tick(At(2.4));
        completed.AddRange(second.Completed);
        Assert.Equal("More text now friend", second.PendingText);

        // Both replies were delivered, each exactly once, in order.
        Assert.Equal(["Sí.", "Sí."], WordsOf(completed));
    }

    [Fact]
    public void Reset_StartsOverAsIfFreshlyCreated()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "Hello world"));
        Assert.Equal("Hello world", Assert.Single(segmenter.Tick(At(1.6)).Completed).Text);

        segmenter.Reset();

        // After a reset a tick completes nothing and the same text starts
        // over as fresh pending text.
        Assert.Empty(segmenter.Tick(At(1.7)).Completed);
        SegmenterUpdate fresh = segmenter.Process(Snap(2.0, "Hello world"));
        Assert.Empty(fresh.Completed);
        Assert.Equal("Hello world", fresh.PendingText);

        // It completes on its own schedule, independently of the old state.
        SegmenterUpdate done = segmenter.Tick(At(3.6));
        Assert.Equal("Hello world", Assert.Single(done.Completed).Text);
        Assert.Equal(At(3.6), done.Completed[0].CompletedAtUtc);
    }

    [Fact]
    public void SpanishAccents_AndQuestionMark_AreHandled()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.Process(Snap(0.0, "¿Cómo está usted?"));
        segmenter.Process(Snap(0.3, "¿Cómo está usted? Muy bien."));
        segmenter.Process(Snap(0.6, "¿Cómo está usted? Muy bien, señor."));

        // The "?" boundary after "usted" matures at 1.4 s; accents and the
        // opening "¿" survive verbatim in the delivered text.
        SegmenterUpdate done = segmenter.Process(Snap(1.4, "¿Cómo está usted? Muy bien, señor. Gracias."));
        CaptionSegment segment = Assert.Single(done.Completed);
        Assert.Equal("¿Cómo está usted?", segment.Text);
        Assert.Equal(At(1.4), segment.CompletedAtUtc);
        Assert.Equal("Muy bien, señor. Gracias.", done.PendingText);
    }

    [Fact]
    public void OddInput_NeverThrows()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // A null snapshot and null text behave like an empty snapshot.
        Assert.Empty(segmenter.Process(null!).Completed);
        Assert.Empty(segmenter.Process(Snap(0.0, null!)).Completed);

        // Whitespace-only text is empty too.
        segmenter.Process(Snap(0.1, "pending words"));
        SegmenterUpdate cleared = segmenter.Process(Snap(0.2, "   \n  "));
        Assert.Equal("pending words", Assert.Single(cleared.Completed).Text);

        // Pure punctuation stays pending and completes by the idle rule.
        segmenter.Process(Snap(0.5, "..."));
        Assert.Equal("...", segmenter.Tick(At(1.0)).PendingText);
        Assert.Equal("...", Assert.Single(segmenter.Tick(At(2.1)).Completed).Text);

        // Ticks and resets on an empty segmenter are harmless.
        segmenter.Reset();
        Assert.Empty(segmenter.Tick(At(3.0)).Completed);
        Assert.Empty(segmenter.Process(Snap(3.1, "a b c")).Completed);
    }

    // ---- New tests for review findings A-D (fix round 1) ----

    [Fact]
    public void RealEnglishCapture_DeliversExactlyTheExpectedSegments()
    {
        // Every caption line from the evidence file, verbatim, with its time.
        var evidence = new (string Time, string Text)[]
        {
            ("16:27:29.314", "Good."),
            ("16:27:29.841", "Good morning."),
            ("16:27:31.160", "Good morning, this is."),
            ("16:27:31.690", "Good morning, this is daniel"),
            ("16:27:31.954", "Good morning, this is daniel brooks"),
            ("16:27:32.217", "Good morning, this is daniel brooks calling"),
            ("16:27:32.744", "Good morning. This is Daniel Brooks calling about."),
            ("16:27:33.008", "Good morning. This is Daniel Brooks calling about my"),
            ("16:27:33.269", "Good morning. This is Daniel Brooks calling about my appointment"),
            ("16:27:33.534", "Good morning. This is Daniel Brooks calling about my appointment on"),
            ("16:27:34.060", "Good morning. This is Daniel Brooks calling about my appointment on Thursday."),
            ("16:27:34.321", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at"),
            ("16:27:34.581", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at three"),
            ("16:27:34.845", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at three thirty"),
            ("16:27:35.898", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three Thirty I."),
            ("16:27:36.159", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three Thirty I need to"),
            ("16:27:36.423", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it."),
            ("16:27:36.948", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to"),
            ("16:27:37.210", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to friday"),
            ("16:27:37.475", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to friday because"),
            ("16:27:37.740", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to Friday because my daughter"),
            ("16:27:38.007", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to Friday because my daughter has"),
            ("16:27:38.530", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at Three thirty. I need to move it to Friday because my daughter has a"),
            ("16:27:38.792", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist."),
            ("16:27:39.057", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit"),
            ("16:27:40.372", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit. Could you please?"),
            ("16:27:41.167", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit. Could you please confirm"),
            ("16:27:41.425", "Good morning, this is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit. Could you please confirm the new"),
            ("16:27:41.952", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit. Could you please confirm the new time by"),
            ("16:27:42.220", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at three thirty. I need to move it to Friday because my daughter has a dentist visit. Could you please confirm the new time by email"),
            ("16:27:43.273", "Good morning. This is Daniel Brooks calling about my appointment on Thursday at 3:30. I need to move it to Friday because my daughter has a dentist visit. Could you please confirm the new time by email?"),
        };

        var segmenter = new CaptionSegmenter(WorkerId);
        var completed = new List<CaptionSegment>();
        DateTime baseTime = new(2026, 1, 1, 16, 27, 0, DateTimeKind.Utc);

        // Feed each snapshot, ticking every 100 ms between them and for 4 s after.
        for (int i = 0; i < evidence.Length; i++)
        {
            (string time, string text) = evidence[i];
            DateTime actualTime = baseTime.Date + DateTime.ParseExact(time, "HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture).TimeOfDay;

            SegmenterUpdate update = segmenter.Process(new CaptionSnapshot(WorkerId, text, actualTime));
            completed.AddRange(update.Completed);

            // Tick every 100 ms until the next snapshot (or 4 s after the last).
            DateTime nextTime = i < evidence.Length - 1
                ? baseTime.Date + DateTime.ParseExact(evidence[i + 1].Time, "HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture).TimeOfDay
                : actualTime.AddSeconds(4.0);
            for (int ms = 100; ms < (nextTime - actualTime).TotalMilliseconds; ms += 100)
            {
                completed.AddRange(segmenter.Tick(actualTime.AddMilliseconds(ms)).Completed);
            }
        }

        // Expected segments, exactly and in order.
        var expected = new[]
        {
            "Good morning.",
            "this is Daniel Brooks calling about my appointment on Thursday at Three thirty.",
            "I need to move it to Friday because my daughter has a dentist visit.",
            "Could you please confirm the new time by email?",
        };

        Assert.Equal(expected.Length, completed.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], completed[i].Text);
        }
    }

    [Fact]
    public void RevisionAfterIdleCompletion_DoubtfulWordIsRepeatedNotLost()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "See you at three thirty." completed by idle.
        segmenter.Process(Snap(0.0, "See you at three thirty."));
        SegmenterUpdate done = segmenter.Tick(At(1.6));
        Assert.Equal("See you at three thirty.", Assert.Single(done.Completed).Text);

        // The snapshot revises "three thirty" to "3:30" and adds "I need".
        // Three boundaries tie on the alignment score and no later word
        // decides between them, so the smallest boundary wins: the doubtful
        // revised word "3:30." is shown again in the pending text rather
        // than lost.
        SegmenterUpdate revised = segmenter.Process(Snap(2.0, "See you at 3:30. I need"));
        Assert.Equal("3:30. I need", revised.PendingText);
    }

    [Fact]
    public void RevisionWithPendingWord_IsNeitherLostNorRepeated()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // The sentence completes first, by the idle rule.
        segmenter.Process(Snap(0.0, "See you at three thirty."));
        SegmenterUpdate done = segmenter.Tick(At(1.6));
        Assert.Equal("See you at three thirty.", Assert.Single(done.Completed).Text);

        // "I" is already pending when the revision arrives.
        segmenter.Process(Snap(2.0, "See you at three thirty. I"));

        // The revision rewrites "three thirty" to "3:30" and adds "need".
        SegmenterUpdate revised = segmenter.Process(Snap(2.3, "See you at 3:30. I need"));

        // "I" is neither lost nor repeated, and nothing completed here:
        // pending is exactly "I need".
        Assert.Empty(revised.Completed);
        Assert.Equal("I need", revised.PendingText);
    }

    [Fact]
    public void ScrolledOffTail_PendingIsExactlyTheNewWords()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // A 14-word text completed by idle.
        string longText = "one two three four five six seven eight nine ten eleven twelve thirteen fourteen";
        segmenter.Process(Snap(0.0, longText));
        SegmenterUpdate done = segmenter.Tick(At(1.6));
        Assert.Equal(longText, Assert.Single(done.Completed).Text);

        // The snapshot holds only the last 4 words plus 3 new ones.
        string scrolled = "eleven twelve thirteen fourteen fifteen sixteen seventeen";
        SegmenterUpdate revised = segmenter.Process(Snap(2.0, scrolled));

        // Pending is exactly the 3 new words.
        Assert.Equal("fifteen sixteen seventeen", revised.PendingText);
    }

    [Fact]
    public void CompletelyDifferentWords_OldPendingCompletedOnce_NewTextPending()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // With nothing completed before: old pending text is completed once.
        segmenter.Process(Snap(0.0, "Some words here"));
        SegmenterUpdate different = segmenter.Process(Snap(0.5, "Completely different words now"));
        Assert.Equal("Some words here", Assert.Single(different.Completed).Text);
        Assert.Equal("Completely different words now", different.PendingText);

        // With a completed tail: same behaviour.
        var segmenter2 = new CaptionSegmenter(WorkerId);
        segmenter2.Process(Snap(0.0, "First sentence."));
        segmenter2.Tick(At(1.6)); // completes "First sentence." by idle

        segmenter2.Process(Snap(2.0, "Some words here"));
        SegmenterUpdate different2 = segmenter2.Process(Snap(2.5, "Completely different words now"));
        Assert.Equal("Some words here", Assert.Single(different2.Completed).Text);
        Assert.Equal("Completely different words now", different2.PendingText);
    }

    [Fact]
    public void ShortReply_WithDefaultOptions_SecondDeliveredOnce()
    {
        var segmenter = new CaptionSegmenter(WorkerId); // default options

        // "Sí." completed by idle.
        segmenter.Process(Snap(0.0, "Sí."));
        SegmenterUpdate first = segmenter.Tick(At(1.6));
        Assert.Equal("Sí.", Assert.Single(first.Completed).Text);

        // "Sí.\nSí." on a new line: the second is delivered once.
        segmenter.Process(Snap(2.0, "Sí.\nSí."));
        SegmenterUpdate second = segmenter.Tick(At(3.6));
        Assert.Equal("Sí.", Assert.Single(second.Completed).Text);
    }

    [Fact]
    public void EmptySnapshot_BetweenReplies_DeliveredAgain()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "Sí." completed.
        segmenter.Process(Snap(0.0, "Sí."));
        SegmenterUpdate first = segmenter.Tick(At(1.6));
        Assert.Equal("Sí.", Assert.Single(first.Completed).Text);

        // Empty snapshot: the screen was cleared.
        segmenter.Process(Snap(2.0, ""));

        // "Sí." again: delivered again (the tail was cleared).
        segmenter.Process(Snap(2.5, "Sí."));
        SegmenterUpdate second = segmenter.Tick(At(4.1));
        Assert.Equal("Sí.", Assert.Single(second.Completed).Text);
    }

    [Fact]
    public void TwoBoundaries_MatureAtDifferentTimes_TickDeliversBoth()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // The first boundary ("friend.") is already in the 0.0 snapshot; the
        // second ("you?") only appears with the 0.5 snapshot, so it matures
        // 0.5 s later than the first.
        segmenter.Process(Snap(0.0, "Hello there friend. And how are you"));
        segmenter.Process(Snap(0.5, "Hello there friend. And how are you? Goodbye now friend"));

        // The first boundary matures at 1.0 s.
        SegmenterUpdate first = segmenter.Tick(At(1.0));
        Assert.Equal("Hello there friend.", Assert.Single(first.Completed).Text);

        // The second boundary is not stable yet at 1.4 s.
        SegmenterUpdate middle = segmenter.Tick(At(1.4));
        Assert.Empty(middle.Completed);

        // It matures at 1.5 s.
        SegmenterUpdate second = segmenter.Tick(At(1.5));
        Assert.Equal("And how are you?", Assert.Single(second.Completed).Text);
    }

    [Fact]
    public void HugeSnapshot_ProcessedTwice_NoException_NoDuplicates()
    {
        var segmenter = new CaptionSegmenter(WorkerId, new SegmenterOptions { MaxPendingWords = 0 });

        // A 5000-word snapshot.
        var words = new string[5000];
        for (int i = 0; i < 5000; i++)
        {
            words[i] = $"word{i}";
        }

        string hugeText = string.Join(" ", words);

        // Process it twice: no exception, nothing delivered twice.
        SegmenterUpdate first = segmenter.Process(Snap(0.0, hugeText));
        SegmenterUpdate second = segmenter.Process(Snap(1.0, hugeText));

        // Nothing should be delivered (no boundary, not idle yet).
        Assert.Empty(first.Completed);
        Assert.Empty(second.Completed);

        // The pending text should be the same both times.
        Assert.Equal(hugeText, second.PendingText);
    }

    [Fact]
    public void SpanishAccents_QuestionMarkSentence_CompletesByBoundary()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "Salud." is the boundary that matures at 1.0 s. The question mark
        // is a boundary too, but no words follow it yet, so only "Salud."
        // completes here.
        segmenter.Process(Snap(0.0, "Salud. ¿Cómo está usted hoy?"));

        SegmenterUpdate update = segmenter.Tick(At(1.0));
        Assert.Equal("Salud.", Assert.Single(update.Completed).Text);
    }

    [Fact]
    public void EllipsisIsASentenceBoundary_WhenFollowedByMoreText()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "Bueno…" ends a sentence; the text after it is pending.
        segmenter.Process(Snap(0.0, "Bueno… ¿Cómo está usted hoy?"));

        SegmenterUpdate update = segmenter.Tick(At(1.0));
        Assert.Equal("Bueno…", Assert.Single(update.Completed).Text);
    }

    [Fact]
    public void RevisionOfWholeSnapshot_NothingCompletedYet()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // Nothing has completed yet: no matured boundary, and the idle rule
        // has not fired because the snapshots arrive within the stable time.
        SegmenterUpdate first = segmenter.Process(Snap(0.0, "morning this is"));
        Assert.Empty(first.Completed);

        SegmenterUpdate second = segmenter.Process(Snap(0.5, "Good morning this is"));
        Assert.Empty(second.Completed);

        // The pending text is the whole second snapshot: the revision kept
        // the words "morning this is" and prefixed "Good".
        Assert.Equal("Good morning this is", second.PendingText);
    }

    [Fact]
    public void ThreeDotsAreNotASentenceBoundary()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // "..." normalizes to an empty comparison form, so no boundary key is
        // ever recorded for it.
        SegmenterUpdate first = segmenter.Process(Snap(0.0, "..."));
        Assert.Empty(first.Completed);
        Assert.Equal("...", first.PendingText);

        // Nothing completed while the text sits below the idle threshold.
        Assert.Empty(segmenter.Tick(At(0.5)).Completed);
        Assert.Equal("...", segmenter.Process(Snap(0.5, "...")).PendingText);
        Assert.Empty(segmenter.Tick(At(1.0)).Completed);

        // More text arrives: the ellipsis never became a boundary key, so the
        // whole thing stays pending as one growing phrase.
        SegmenterUpdate grown = segmenter.Process(Snap(1.0, "... hello"));
        Assert.Empty(grown.Completed);
        Assert.Equal("... hello", grown.PendingText);
    }

    [Fact]
    public void StartAfter_ThenTheSameTextAgain_DeliversNothing()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.StartAfter(Snap(0.0, "Hello there friend"));

        // The same text arrives again: it aligns against the tail stored by
        // StartAfter, so nothing is pending and nothing is delivered.
        SegmenterUpdate update = segmenter.Process(Snap(0.3, "Hello there friend"));
        Assert.Empty(update.Completed);
        Assert.Empty(update.PendingText);

        // Ticks beyond the idle time deliver nothing.
        Assert.Empty(segmenter.Tick(At(1.9)).Completed);
        Assert.Empty(segmenter.Tick(At(3.0)).Completed);
    }

    [Fact]
    public void StartAfter_OldTextPlusNewWords_OnlyTheNewWordsAreDeliveredOnce()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.StartAfter(Snap(0.0, "Hello there friend"));

        // New words arrive after the text that was already on screen.
        SegmenterUpdate update = segmenter.Process(Snap(0.3, "Hello there friend how are you"));
        Assert.Empty(update.Completed);
        Assert.Equal("how are you", update.PendingText);

        // The new words complete once the pending text goes idle...
        SegmenterUpdate done = segmenter.Tick(At(1.8));
        Assert.Equal("how are you", Assert.Single(done.Completed).Text);
        Assert.Equal(At(1.8), done.Completed[0].CompletedAtUtc);
        Assert.Empty(done.PendingText);

        // ...and exactly once: later Ticks and the same text again deliver
        // nothing more.
        Assert.Empty(segmenter.Tick(At(3.0)).Completed);
        SegmenterUpdate again = segmenter.Process(Snap(3.3, "Hello there friend how are you"));
        Assert.Empty(again.Completed);
        Assert.Empty(again.PendingText);
        Assert.Empty(segmenter.Tick(At(5.0)).Completed);
    }

    [Fact]
    public void StartAfter_RevisedOldTextPlusNewWords_OnlyTheNewWordsAreDelivered()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.StartAfter(Snap(0.0, "the cat sat on the mat"));

        // The engine revised the old text: "The" capitalised, "mat." gained
        // a full stop and "the" before it became "a". New words arrived too.
        SegmenterUpdate update = segmenter.Process(Snap(0.3, "The cat sat on a mat. and ran away"));
        Assert.Empty(update.Completed);
        Assert.Equal("and ran away", update.PendingText);

        // Only the new words are delivered, once.
        SegmenterUpdate done = segmenter.Tick(At(2.0));
        Assert.Equal("and ran away", Assert.Single(done.Completed).Text);
        Assert.Equal(["and", "ran", "away"], WordsOf(done.Completed));
        Assert.Empty(segmenter.Tick(At(4.0)).Completed);
    }

    [Fact]
    public void StartAfter_TopScrolledAway_OnlyTheNewWordsAreDelivered()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        // Fourteen words on screen at the start; only the last twelve
        // comparison forms (AlignmentWords) become the completed tail.
        segmenter.StartAfter(Snap(0.0,
            "one two three four five six seven eight nine ten eleven twelve thirteen fourteen"));

        // The top of the old text scrolled away: the snapshot shows the last
        // three old words plus two new ones.
        SegmenterUpdate update = segmenter.Process(Snap(0.3, "twelve thirteen fourteen fifteen sixteen"));
        Assert.Empty(update.Completed);
        Assert.Equal("fifteen sixteen", update.PendingText);

        SegmenterUpdate done = segmenter.Tick(At(1.9));
        Assert.Equal("fifteen sixteen", Assert.Single(done.Completed).Text);
        Assert.Equal(["fifteen", "sixteen"], WordsOf(done.Completed));
        Assert.Empty(segmenter.Tick(At(4.0)).Completed);
    }

    [Fact]
    public void StartAfter_MiddleOfSentence_OnlyTheContinuationIsDelivered()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.StartAfter(Snap(0.0, "Hello there friend. And how are"));

        // The sentence continues after the start snapshot; only the
        // continuation is new.
        SegmenterUpdate update = segmenter.Process(Snap(0.3, "Hello there friend. And how are you today"));
        Assert.Empty(update.Completed);
        Assert.Equal("you today", update.PendingText);

        SegmenterUpdate done = segmenter.Tick(At(1.8));
        Assert.Equal("you today", Assert.Single(done.Completed).Text);
        Assert.Empty(done.PendingText);
    }

    [Fact]
    public void StartAfter_ScreenCleared_TheNewTextIsDeliveredInFull()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        segmenter.StartAfter(Snap(0.0, "Some old text here"));

        // The screen is cleared: the tail stored by StartAfter goes with it,
        // and nothing was pending, so nothing is delivered.
        SegmenterUpdate cleared = segmenter.Process(Snap(0.3, ""));
        Assert.Empty(cleared.Completed);
        Assert.Empty(cleared.PendingText);

        // Different text arrives: nothing aligns against the cleared tail,
        // so all of it is new.
        SegmenterUpdate fresh = segmenter.Process(Snap(0.6, "Completely different words now"));
        Assert.Empty(fresh.Completed);
        Assert.Equal("Completely different words now", fresh.PendingText);

        Assert.Empty(segmenter.Tick(At(2.0)).Completed);

        SegmenterUpdate done = segmenter.Tick(At(2.1));
        Assert.Equal("Completely different words now", Assert.Single(done.Completed).Text);
        Assert.Empty(done.PendingText);
    }

    [Fact]
    public void StartAfter_EmptyText_TheNextTextIsDeliveredInFull()
    {
        // Empty text, text without letters and digits and a null snapshot
        // all behave like Reset: the next text is delivered in full.
        CaptionSnapshot[] starts = [Snap(0.0, ""), Snap(0.0, "..."), null!];
        foreach (CaptionSnapshot start in starts)
        {
            var segmenter = new CaptionSegmenter(WorkerId);
            segmenter.StartAfter(start);

            SegmenterUpdate first = segmenter.Process(Snap(0.3, "Hello world friend"));
            Assert.Empty(first.Completed);
            Assert.Equal("Hello world friend", first.PendingText);

            // Still below the idle threshold: nothing completes.
            Assert.Empty(segmenter.Tick(At(1.0)).Completed);

            SegmenterUpdate done = segmenter.Tick(At(1.8));
            Assert.Equal("Hello world friend", Assert.Single(done.Completed).Text);
            Assert.Empty(done.PendingText);
        }
    }

    [Fact]
    public void StartAfter_WhilePending_DropsThePendingText()
    {
        var segmenter = new CaptionSegmenter(WorkerId);

        SegmenterUpdate first = segmenter.Process(Snap(0.0, "Hello world"));
        Assert.Equal("Hello world", first.PendingText);

        // A new session starts while "Hello world" is still pending:
        // StartAfter resets first, so the pending text is dropped, not
        // delivered.
        segmenter.StartAfter(Snap(0.5, "Some other text"));

        SegmenterUpdate second = segmenter.Process(Snap(0.9, "Some other text more words"));
        Assert.Empty(second.Completed);
        Assert.Equal("more words", second.PendingText);

        // 2.5 s is 1.6 s after the snapshot: past the idle threshold. (2.4 s
        // would land one tick short of 1.5 s: AddSeconds truncates, and the
        // double 2.4 is just below 2.4.)
        SegmenterUpdate done = segmenter.Tick(At(2.5));
        Assert.Equal("more words", Assert.Single(done.Completed).Text);
        Assert.Empty(done.PendingText);

        // The dropped words were never delivered.
        Assert.Equal(["more", "words"], WordsOf(done.Completed));
    }

    [Fact]
    public void LongGrowingText_IsCutWithoutLosingOrRepeatingWords()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        var completed = new List<CaptionSegment>();
        var words = new List<string>();

        for (int i = 0; i < 120; i++)
        {
            words.Add($"word{i}");
            SegmenterUpdate update = segmenter.Process(Snap(i * 0.01, string.Join(" ", words)));
            completed.AddRange(update.Completed);

            Assert.All(update.Completed, segment => Assert.True(SplitWords(segment.Text).Length <= 40));
            Assert.True(SplitWords(update.PendingText).Length <= 40);
        }

        completed.AddRange(segmenter.Tick(At(3.0)).Completed);

        Assert.All(completed, segment => Assert.True(SplitWords(segment.Text).Length <= 40));
        Assert.Equal(words, WordsOf(completed));
    }

    [Fact]
    public void LongGrowingTextWithOnlyLastSixtyWordsVisible_DoesNotLoseWords()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        var completed = new List<CaptionSegment>();
        var words = new List<string>();

        for (int i = 0; i < 120; i++)
        {
            words.Add($"word{i}");
            string visible = string.Join(" ", words.Skip(Math.Max(0, words.Count - 60)));
            SegmenterUpdate update = segmenter.Process(Snap(i * 0.01, visible));
            completed.AddRange(update.Completed);

            Assert.All(update.Completed, segment => Assert.True(SplitWords(segment.Text).Length <= 40));
            Assert.True(SplitWords(update.PendingText).Length <= 40);
        }

        completed.AddRange(segmenter.Tick(At(3.0)).Completed);

        Assert.Equal(words, WordsOf(completed));
    }

    [Fact]
    public void LengthCut_UsesLastPermittedComma_AndIgnoresEarlyAndHeldBackCommas()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] words = DistinctWords(50);
        words[9] = "word9,";   // Before MinCutWords.
        words[24] = "word24,"; // An earlier permitted comma.
        words[29] = "word29,"; // The last permitted comma.
        words[44] = "word44,"; // Inside the eight held-back words.

        SegmenterUpdate update = segmenter.Process(Snap(0.0, string.Join(" ", words)));

        Assert.Equal(string.Join(" ", words.Take(30)), Assert.Single(update.Completed).Text);
        Assert.Equal(20, SplitWords(update.PendingText).Length);
    }

    [Fact]
    public void LengthCut_PrefersUnmaturedSentenceEndOverLaterComma()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] words = DistinctWords(45);
        words[19] = "word19.";
        words[29] = "word29,";

        SegmenterUpdate update = segmenter.Process(Snap(0.0, string.Join(" ", words)));

        Assert.Equal(string.Join(" ", words.Take(20)), Assert.Single(update.Completed).Text);
        Assert.Equal(25, SplitWords(update.PendingText).Length);
    }

    [Fact]
    public void LengthCut_WaitsForHeldBackSentenceEndOnlyNearTheLimit()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        var words = DistinctWords(41).ToList();
        words[37] = "word37."; // In the newest eight words at 41 words.

        SegmenterUpdate waiting = segmenter.Process(Snap(0.0, string.Join(" ", words)));
        Assert.Empty(waiting.Completed);
        Assert.Equal(41, SplitWords(waiting.PendingText).Length);

        for (int i = 41; i < 51; i++)
        {
            words.Add($"word{i}");
        }

        SegmenterUpdate cut = segmenter.Process(Snap(0.1, string.Join(" ", words)));
        Assert.Equal(string.Join(" ", words.Take(38)), Assert.Single(cut.Completed).Text);
        Assert.Equal(13, SplitWords(cut.PendingText).Length);
    }

    [Fact]
    public void LengthCut_HeldBackSentenceEndWaitsOnlyInsideMargin()
    {
        var waitingSegmenter = new CaptionSegmenter(WorkerId);
        string[] waitingWords = DistinctWords(50);
        waitingWords[46] = "word46.";

        SegmenterUpdate waiting = waitingSegmenter.Process(Snap(0.0, string.Join(" ", waitingWords)));

        Assert.Empty(waiting.Completed);
        Assert.Equal(string.Join(" ", waitingWords), waiting.PendingText);

        var cuttingSegmenter = new CaptionSegmenter(WorkerId);
        string[] cuttingWords = DistinctWords(51);
        cuttingWords[47] = "word47.";

        SegmenterUpdate cutting = cuttingSegmenter.Process(Snap(0.0, string.Join(" ", cuttingWords)));

        Assert.Equal(string.Join(" ", cuttingWords.Take(43)), Assert.Single(cutting.Completed).Text);
        Assert.Equal(string.Join(" ", cuttingWords.Skip(43)), cutting.PendingText);
        Assert.Equal(8, SplitWords(cutting.PendingText).Length);
    }

    [Fact]
    public void LengthCut_ExactlyAtLimitDoesNotCut_ButNextWordCutsAtHoldBackLimit()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] words = DistinctWords(41);

        SegmenterUpdate at40 = segmenter.Process(Snap(0.0, string.Join(" ", words.Take(40))));
        Assert.Empty(at40.Completed);
        Assert.Equal(40, SplitWords(at40.PendingText).Length);

        SegmenterUpdate at41 = segmenter.Process(Snap(0.1, string.Join(" ", words)));
        Assert.Equal(33, SplitWords(Assert.Single(at41.Completed).Text).Length);
        Assert.Equal(8, SplitWords(at41.PendingText).Length);
    }

    [Fact]
    public void LengthCut_DisabledWithZeroLimit()
    {
        var segmenter = new CaptionSegmenter(WorkerId, new SegmenterOptions { MaxPendingWords = 0 });
        string text = string.Join(" ", DistinctWords(100));

        SegmenterUpdate update = segmenter.Process(Snap(0.0, text));

        Assert.Empty(update.Completed);
        Assert.Equal(100, SplitWords(update.PendingText).Length);
    }

    [Fact]
    public void RevisionAfterLengthCut_DoesNotRepeatDeliveredWord()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] original = DistinctWords(42);
        SegmenterUpdate first = segmenter.Process(Snap(0.0, string.Join(" ", original.Take(41))));
        var completed = first.Completed.ToList();

        string[] revised = original.ToArray();
        revised[0] = "revised";
        SegmenterUpdate revision = segmenter.Process(Snap(0.1, string.Join(" ", revised)));
        completed.AddRange(revision.Completed);
        completed.AddRange(segmenter.Tick(At(2.0)).Completed);

        Assert.DoesNotContain("revised", completed.SelectMany(segment => SplitWords(segment.Text)));
        Assert.Equal(original, WordsOf(completed));
    }

    [Fact]
    public void Tick_AlsoCutsLongPendingTextOnePartPerStep()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] words = DistinctWords(100);
        words[19] = "word19,";

        SegmenterUpdate first = segmenter.Process(Snap(0.0, string.Join(" ", words)));
        Assert.Equal(20, SplitWords(Assert.Single(first.Completed).Text).Length);

        SegmenterUpdate second = segmenter.Tick(At(0.1));
        Assert.Equal(50, SplitWords(Assert.Single(second.Completed).Text).Length);

        SegmenterUpdate third = segmenter.Tick(At(0.2));
        Assert.Empty(third.Completed);
        Assert.Equal(30, SplitWords(third.PendingText).Length);

        SegmenterUpdate rest = segmenter.Tick(At(1.6));
        Assert.Equal(30, SplitWords(Assert.Single(rest.Completed).Text).Length);
        Assert.Equal(words, WordsOf(first.Completed.Concat(second.Completed).Concat(rest.Completed)));
    }

    [Fact]
    public void LongSnapshot_TicksCutAtMostFiftyWordsPerPart()
    {
        var segmenter = new CaptionSegmenter(WorkerId);
        string[] words = DistinctWords(300);
        var completed = new List<CaptionSegment>();

        SegmenterUpdate update = segmenter.Process(Snap(0.0, string.Join(" ", words)));
        completed.AddRange(update.Completed);
        Assert.True(SplitWords(Assert.Single(update.Completed).Text).Length <= 50);

        for (int tick = 1; tick <= 5; tick++)
        {
            update = segmenter.Tick(At(tick * 0.1));
            completed.AddRange(update.Completed);
            Assert.True(SplitWords(Assert.Single(update.Completed).Text).Length <= 50);
        }

        Assert.Equal(8, SplitWords(update.PendingText).Length);
        completed.AddRange(segmenter.Tick(At(2.0)).Completed);

        Assert.All(completed, segment => Assert.True(SplitWords(segment.Text).Length <= 50));
        Assert.Equal(words, WordsOf(completed));
    }

    [Fact]
    public void SmallMaxPendingWords_CapsPartsAtMaxPlusMargin()
    {
        var segmenter = new CaptionSegmenter(
            WorkerId,
            new SegmenterOptions { MaxPendingWords = 10 });
        string[] words = DistinctWords(100);
        var completed = new List<CaptionSegment>();

        SegmenterUpdate update = segmenter.Process(Snap(0.0, string.Join(" ", words)));
        completed.AddRange(update.Completed);
        Assert.Equal(20, SplitWords(Assert.Single(update.Completed).Text).Length);

        for (int tick = 1; tick <= 4; tick++)
        {
            update = segmenter.Tick(At(tick * 0.1));
            completed.AddRange(update.Completed);
            Assert.True(SplitWords(Assert.Single(update.Completed).Text).Length <= 20);
        }

        Assert.Equal(8, SplitWords(update.PendingText).Length);
        completed.AddRange(segmenter.Tick(At(2.0)).Completed);

        Assert.All(completed, segment => Assert.True(SplitWords(segment.Text).Length <= 20));
        Assert.Equal(words, WordsOf(completed));
    }
}