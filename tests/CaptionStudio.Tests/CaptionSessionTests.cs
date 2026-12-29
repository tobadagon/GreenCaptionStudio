using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="CaptionSession"/>: a two-recognizer conversation
/// session (two sources, one <see cref="ConversationTracker"/>, one
/// translation pipeline per direction) on a fake clock. Every wait uses
/// signals with a timeout — never fixed sleeps.
/// </summary>
public class CaptionSessionTests
{
    private static readonly DateTime SessionStartUtc =
        new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private const string EnglishSentence =
        "Good morning this is Daniel Brooks calling about my appointment on Thursday afternoon";

    private const string SpanishSentence =
        "Buenas tardes le llamo para confirmar la reunion de manana por la tarde";

    private const string NeutralText = "some more partial text here";

    private const string EnglishWorkerId = "english";
    private const string SpanishWorkerId = "spanish";

    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(10);

    // The same knob set the tracker tests use: sentences complete on a
    // stable boundary (>= 100 ms) or after 150 ms of no snapshot.
    private static readonly SegmenterOptions SmallOptions = new()
    {
        StableTime = TimeSpan.FromMilliseconds(100),
        IdleTime = TimeSpan.FromMilliseconds(150),
        MinWordsAfter = 3,
        AlignmentWords = 4,
    };

    private static CaptionSnapshot Snapshot(SpokenLanguage language, string text, DateTime observedUtc) =>
        new(language == SpokenLanguage.English ? EnglishWorkerId : SpanishWorkerId, text, observedUtc);

    // ------------------------------------------------------------------
    // Accepted before translated; each language goes to its own pipeline.
    // ------------------------------------------------------------------

    [Fact]
    public async Task AcceptedSentence_is_raised_before_SentenceTranslated()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        await f.Session.StartAsync();

        // First snapshot per recognizer within 1 s of the session start
        // never completes (tracker rule); move the clock past that window.
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2); // boundary matured + idle

        using var order = new Collector<string>();
        f.Session.SentenceAccepted += (_, e) => order.Add("accepted");
        f.Session.SentenceTranslated += (_, e) => order.Add("translated");

        // The sentence was raised before this test subscribed, so wait for
        // the worker to catch up, then exercise the ordering again: a fresh
        // sentence arrives while the collector is already wired.
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, NeutralText, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await order.WaitForCount(1, WaitTimeout);
        Assert.Equal("accepted", order.Entries[0]);

        // Release the pipeline gate so SentenceTranslated fires.
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await order.WaitForCount(2, WaitTimeout);
        Assert.Equal("accepted", order.Entries[0]);
        Assert.Equal("translated", order.Entries[1]);

        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Each_sentence_goes_to_its_own_language_pipeline()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        // Wire the routing collectors BEFORE anything can be translated, so
        // no SentenceTranslated is missed while the test sets up.
        using var english = new Collector<TranslatedSegment>();
        using var spanish = new Collector<TranslatedSegment>();
        f.Session.SentenceTranslated += (_, e) =>
        {
            if (e.Source.WorkerId == EnglishWorkerId)
            {
                english.Add(e);
            }
            else if (e.Source.WorkerId == SpanishWorkerId)
            {
                spanish.Add(e);
            }
        };

        await f.Session.StartAsync();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);

        f.Clock.Advance(1.5);
        f.SpanishSource.Raise(Snapshot(SpokenLanguage.Spanish, SpanishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);

        // Both sentences must land in the right pipeline, keyed by the
        // worker id that raised the snapshot.
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        await f.SpanishProvider.WaitForRequestCount(1, WaitTimeout);
        Assert.Equal(EnglishSentence, f.EnglishProvider.Requests[0].Request.Text);
        Assert.Equal(SpanishSentence, f.SpanishProvider.Requests[0].Request.Text);

        // Release both gates; each translation must surface through
        // SentenceTranslated, routed to the speaking worker's collector.
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("en"));
        f.SpanishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("es"));
        await english.WaitForCount(1, WaitTimeout);
        await spanish.WaitForCount(1, WaitTimeout);
        Assert.Equal(EnglishSentence, english.Entries[0].Source.Text);
        Assert.Equal("en", english.Entries[0].Translation);
        Assert.Equal(SpanishSentence, spanish.Entries[0].Source.Text);
        Assert.Equal("es", spanish.Entries[0].Translation);

        await f.Session.StopAsync();
    }

    // ------------------------------------------------------------------
    // Ticks finish a sentence even with no new snapshot.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Ticks_finish_a_pending_sentence_when_no_snapshot_arrives()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        await f.Session.StartAsync();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));

        // No further snapshot: the worker's Tick must complete the text
        // after IdleTime. The clock must move for the tracker to see it.
        f.Clock.Advance(2);

        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        Assert.Equal(EnglishSentence, f.EnglishProvider.Requests[0].Request.Text);

        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);

        await f.Session.StopAsync();
    }

    // ------------------------------------------------------------------
    // PendingChanged lifecycle.
    // ------------------------------------------------------------------

    [Fact]
    public async Task PendingChanged_reports_partial_text_and_clears_on_stop()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        await f.Session.StartAsync();

        using var pending = new Collector<PendingCaption>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05); // less than StableTime: still partial

        await pending.WaitForCount(1, WaitTimeout);
        Assert.Equal(SpokenLanguage.English, pending.Entries[0].Language);
        Assert.Equal("Hello there friend", pending.Entries[0].Text);

        // Same text again must not raise a second event: PendingChanged only
        // fires when the language or the text differs from the last raise.
        // The different text that follows proves the dedupe is on the last
        // raise, not on "the first": exactly two partial events in total.
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend really", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(2, WaitTimeout);
        Assert.Equal(2, pending.Entries.Count);
        Assert.Equal("Hello there friend really", pending.Entries[1].Text);

        // Stop: the partial text was never accepted, so the session raises
        // the clearing PendingChanged(null, ""). The stop happens only after
        // the worker drained every snapshot, so the total is deterministic:
        // two partial events plus the clear — never a third partial one.
        await f.Session.StopAsync();
        await pending.WaitForCount(3, WaitTimeout);
        Assert.Equal(3, pending.Entries.Count);
        Assert.Null(pending.Entries[2].Language);
        Assert.Equal("", pending.Entries[2].Text);
    }

    [Fact]
    public async Task PendingChanged_is_not_raised_when_nothing_was_pending()
    {
        await using SessionFixture f = new();
        await f.Session.StartAsync();

        using var pending = new Collector<PendingCaption>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);

        await f.Session.StopAsync();
        Assert.False(pending.Collected);
    }

    // ------------------------------------------------------------------
    // Source start failure: everything started is stopped, then rethrown.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Source_start_failure_stops_everything_started_and_rethrows()
    {
        await using SessionFixture f = new();
        f.FailingSource.StartShouldFail = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await f.Session.StartAsync());

        // The sources that started must have been stopped, and the session
        // must be restartable afterwards.
        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
        Assert.True(f.EnglishSource.Started);

        // The failing source is the Spanish one in this fixture setup.
        f.FailingSource.StartShouldFail = false;
        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.SpanishSource.Raise(Snapshot(SpokenLanguage.Spanish, SpanishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.SpanishProvider.WaitForRequestCount(1, WaitTimeout);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Double_start_throws_and_the_session_is_usable_afterwards()
    {
        await using SessionFixture f = new();
        await f.Session.StartAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Session.StartAsync());

        // The session kept running: it still accepts sentences.
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);
        await f.Session.StopAsync();
    }

    // ------------------------------------------------------------------
    // Stop semantics.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Stop_before_start_is_a_no_op()
    {
        await using SessionFixture f = new();
        await f.Session.StopAsync(); // must not throw
        await f.Session.StartAsync();
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Stop_during_translation_completes_only_after_the_provider_releases()
    {
        await using SessionFixture f = new();
        f.EnglishProvider.IgnoreCancellation = true;
        f.Session.Mode = LanguageMode.Automatic;

        await f.Session.StartAsync();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);

        // Stop while the provider is blocked: it must not complete until
        // the in-flight translation releases.
        int pendingBefore = f.PendingEvents.Count;
        Task stop = f.Session.StopAsync();
        Assert.False(stop.IsCompleted);

        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await stop.WaitAsync(WaitTimeout);

        // The pipeline worker dropped the result (cancellation observed),
        // so SentenceTranslated never fires; the pending text was never
        // accepted.
        Assert.Empty(f.EnglishCollector.Entries);

        // StopAsync returned, so the worker has drained and every event is
        // final: nothing more may arrive, and nothing was pending to clear.
        Assert.Equal(pendingBefore, f.PendingEvents.Count);
    }

    [Fact]
    public async Task Two_concurrent_stops_both_wait_for_the_same_stop()
    {
        await using SessionFixture f = new();
        await f.Session.StartAsync();

        Task first = f.Session.StopAsync();
        Task second = f.Session.StopAsync();

        await Task.WhenAll(first, second).WaitAsync(WaitTimeout);

        // The session is stopped cleanly and restartable.
        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Restart_after_stop_works()
    {
        await using SessionFixture f = new();
        await f.Session.StartAsync();
        await f.Session.StopAsync();

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Dispose_stops_the_session_and_disposes_sources()
    {
        SessionFixture f = new();
        await f.Session.StartAsync();

        await f.DisposeAsync();

        Assert.True(f.EnglishSource.Disposed);
        Assert.True(f.SpanishSource.Disposed);
        Assert.True(f.EnglishSource.Stopped);
    }

    // ------------------------------------------------------------------
    // Event resilience.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Throwing_subscriber_does_not_break_the_session_or_other_subscribers()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        f.Session.SentenceAccepted += (_, _) => throw new InvalidOperationException("boom");
        f.Session.PendingChanged += (_, _) => throw new InvalidOperationException("boom");

        using var accepted = new Collector<AcceptedSentence>();
        f.Session.SentenceAccepted += (_, e) => accepted.Add(e);

        await f.Session.StartAsync();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);

        await accepted.WaitForCount(1, WaitTimeout);

        // The worker kept running: the translation still completes.
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("ok"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);

        await f.Session.StopAsync();
    }

    // ------------------------------------------------------------------
    // Mode is usable from any thread.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Mode_can_change_from_another_thread_while_the_worker_runs()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;

        await f.Session.StartAsync();

        // Change Mode repeatedly from a background thread while the worker
        // ticks. Only English and Automatic: both accept the English
        // sentences below, so the churn can never reject one mid-flight.
        // The short pacing delay keeps the loop from burning a whole core.
        using var cts = new CancellationTokenSource();
        Task changer = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                f.Session.Mode = LanguageMode.English;
                f.Session.Mode = LanguageMode.Automatic;
                Thread.Sleep(1);
            }
        });

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);

        // The first sentence completes on the worker's tick and reaches the
        // provider. Release its gate so the pipeline worker is free for the
        // second sentence; the translation must surface through the session.
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("en1"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);

        // A later sentence still flows through the session while Mode churns.
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, NeutralText, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(2, WaitTimeout);
        f.EnglishProvider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("en2"));
        await f.EnglishCollector.WaitForCount(2, WaitTimeout);
        Assert.Equal(NeutralText, f.EnglishCollector.Entries[1].Source.Text);

        cts.Cancel();
        await changer.WaitAsync(WaitTimeout);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Mode_set_before_start_refuses_the_other_language()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Spanish;

        // Wire the collector before anything can be accepted, so no
        // SentenceAccepted is missed while the test sets up.
        using var accepted = new Collector<AcceptedSentence>();
        f.Session.SentenceAccepted += (_, e) => accepted.Add(e);

        await f.Session.StartAsync();

        // First snapshot per recognizer within 1 s of the session start
        // never completes (tracker rule); move the clock past that window.
        f.Clock.Advance(1.5);

        // Both recognizers speak at the same time. Mode was set to Spanish
        // before the start, so only the Spanish sentence may be accepted.
        DateTime now = f.Clock.NowUtc;
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, now));
        f.SpanishSource.Raise(Snapshot(SpokenLanguage.Spanish, SpanishSentence, now));
        f.Clock.Advance(2); // boundary matured + idle

        await accepted.WaitForCount(1, WaitTimeout);
        Assert.Equal(SpanishSentence, accepted.Entries[0].Segment.Text);

        await f.Session.StopAsync();

        // Stopping changed nothing: still exactly one entry, and the
        // English pipeline was never asked to translate.
        Assert.Single(accepted.Entries);
        Assert.Empty(f.EnglishProvider.Requests);
    }

    // ------------------------------------------------------------------
    // Construction.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Constructor_rejects_non_positive_tick_interval()
    {
        await using SessionFixture f = new();
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new CaptionSession(f.EnglishSource, f.SpanishSource, f.EnglishPipeline.Pipeline,
                f.SpanishPipeline.Pipeline, f.Tracker, f.Clock, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new CaptionSession(f.EnglishSource, f.SpanishSource, f.EnglishPipeline.Pipeline,
                f.SpanishPipeline.Pipeline, f.Tracker, f.Clock, TimeSpan.FromSeconds(-1)));
    }

    // ------------------------------------------------------------------
    // Repairs: restart, the start/stop race, a snapshot flood, a source
    // that fails to stop, and a worker that fails.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Stop_start_stop_again_really_stops_the_sources()
    {
        await using SessionFixture f = new();

        await f.Session.StartAsync();
        await f.Session.StopAsync();
        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
        Assert.Equal(1, f.EnglishSource.StopCount);
        Assert.Equal(1, f.SpanishSource.StopCount);

        // Restart and stop again. The stale-_stopTask bug returned the old
        // finished task here and stopped nothing, leaving StopCount at 1.
        await f.Session.StartAsync();
        await f.Session.StopAsync();
        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
        Assert.Equal(2, f.EnglishSource.StopCount);
        Assert.Equal(2, f.SpanishSource.StopCount);
    }

    [Fact]
    public async Task Stop_during_a_blocked_start_waits_then_stops()
    {
        await using SessionFixture f = new();
        f.SpanishSource.ArmStartGate();

        Task start = f.Session.StartAsync();
        await f.SpanishSource.StartEntered.WaitAsync(WaitTimeout);

        // The session holds the start/stop semaphore while the Spanish
        // source's gated start waits, so this stop cannot run yet.
        Task stop = f.Session.StopAsync();
        Assert.False(stop.IsCompleted);

        f.SpanishSource.ReleaseStart();
        await start.WaitAsync(WaitTimeout);
        await stop.WaitAsync(WaitTimeout);

        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
        Assert.Equal(1, f.EnglishSource.StopCount);
        Assert.Equal(1, f.SpanishSource.StopCount);
    }

    [Fact]
    public async Task A_flood_of_snapshots_still_delivers_the_last_pending_text()
    {
        await using SessionFixture f = new();

        using var pending = new Collector<PendingCaption>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);

        await f.Session.StartAsync();

        // Past the first-snapshot rule, so the first raise takes the normal
        // path instead of being treated as text already on screen.
        f.Clock.Advance(1.5);

        // 1000 identical snapshots in a row. The clock never moves, so no
        // segment completes and only the first raise reaches PendingChanged.
        const string Flood = "repeating partial text for the flood";
        for (int i = 0; i < 1000; i++)
        {
            f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, Flood, f.Clock.NowUtc));
        }

        await pending.WaitForCount(1, WaitTimeout);
        Assert.Equal(Flood, pending.Entries[0].Text);

        // A different last text must still arrive: the unbounded queue never
        // dropped it, and the dedupe keys on the last raise, not the first.
        const string Last = "the final different text";
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, Last, f.Clock.NowUtc));

        await pending.WaitForCount(2, WaitTimeout);
        Assert.Equal(2, pending.Entries.Count);
        Assert.Equal(Last, pending.Entries[1].Text);

        await f.Session.StopAsync();
    }

    [Fact]
    public async Task A_source_that_fails_to_stop_still_stops_the_other_and_disposes()
    {
        await using SessionFixture f = new();
        f.EnglishSource.StopShouldFail = true;

        await f.Session.StartAsync();

        // The stop runs every step and rethrows the first source exception.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await f.Session.StopAsync());

        // The failing source was not stopped; the other one was.
        Assert.False(f.EnglishSource.Stopped);
        Assert.Equal(0, f.EnglishSource.StopCount);
        Assert.True(f.SpanishSource.Stopped);
        Assert.Equal(1, f.SpanishSource.StopCount);

        // DisposeAsync joins the same faulted stop task, captures its
        // exception, still disposes everything, and rethrows at the end.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await f.Session.DisposeAsync());
        Assert.True(f.EnglishSource.Disposed);
        Assert.True(f.SpanishSource.Disposed);
    }

    [Fact]
    public async Task A_worker_failure_is_reported_once_and_stop_still_completes()
    {
        // A clock at DateTime.MinValue makes the picker's evidence window
        // (now - 60 s) underflow inside the worker's first tick. The kind
        // must be Utc: an Unspecified value is read as local time by the
        // fake clock's DateTimeOffset and would be shifted off MinValue.
        await using SessionFixture f = new(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));

        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);

        await f.Session.StartAsync();

        await failed.WaitForCount(1, WaitTimeout);

        // A later source loss must not replace or duplicate the worker's
        // failure notification for this run.
        f.EnglishSource.RaiseLost("source ended after worker failure");
        Assert.Single(failed.Entries);

        // The worker already ended, so the stop finds nothing to drain and
        // completes; the worker's exception was reported by Failed only.
        await f.Session.StopAsync();

        // The worker's catch sits outside the loop: Failed is raised once.
        Assert.Single(failed.Entries);
    }

    // ------------------------------------------------------------------
    // A caption source that ends by itself.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Lost_during_start_fails_start_and_cleans_up_without_Failed()
    {
        await using SessionFixture f = new();
        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);
        f.EnglishSource.ArmStartGate();

        Task start = f.Session.StartAsync();
        await f.EnglishSource.StartEntered.WaitAsync(WaitTimeout);
        f.EnglishSource.RaiseLost("the English engine ended");

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await start.WaitAsync(WaitTimeout));
        Assert.Equal("the English engine ended", exception.Message);
        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
        Assert.False(failed.Collected);

        // Let the fake's abandoned start finish; the session has already
        // unsubscribed and cleaned up without waiting for that start.
        f.EnglishSource.ReleaseStart();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_after_start_raises_Failed_once_with_the_source_text(bool english)
    {
        await using SessionFixture f = new();
        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);
        await f.Session.StartAsync();

        FakeSource source = english ? f.EnglishSource : f.SpanishSource;
        FakeSource other = english ? f.SpanishSource : f.EnglishSource;
        source.RaiseLost("source ended by itself");
        await failed.WaitForCount(1, WaitTimeout);

        InvalidOperationException exception = Assert.IsType<InvalidOperationException>(failed.Entries[0]);
        Assert.Equal("source ended by itself", exception.Message);

        // Only the first loss of a run owns the notification, regardless of
        // which of the two sources raises the later losses.
        source.RaiseLost("second loss");
        other.RaiseLost("loss from the other source");
        await f.Session.StopAsync();
        Assert.Single(failed.Entries);
    }

    [Fact]
    public async Task Lost_after_stop_began_is_ignored()
    {
        await using SessionFixture f = new();
        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);
        await f.Session.StartAsync();

        f.EnglishSource.ArmStopGate();
        Task stop = f.Session.StopAsync();
        await f.EnglishSource.StopEntered.WaitAsync(WaitTimeout);

        f.EnglishSource.RaiseLost("too late");
        f.SpanishSource.RaiseLost("too late from the other source");
        f.EnglishSource.ReleaseStop();
        await stop.WaitAsync(WaitTimeout);

        // StopAsync has returned and the subscriptions are gone as well.
        f.EnglishSource.RaiseLost("after stop");
        Assert.False(failed.Collected);
    }

    [Fact]
    public async Task Lost_state_is_fresh_for_a_new_run()
    {
        await using SessionFixture f = new();
        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);

        await f.Session.StartAsync();
        f.EnglishSource.RaiseLost("first run loss");
        await failed.WaitForCount(1, WaitTimeout);
        await f.Session.StopAsync();

        await f.Session.StartAsync();
        f.SpanishSource.RaiseLost("second run loss");
        await failed.WaitForCount(2, WaitTimeout);
        Assert.Equal("second run loss",
            Assert.IsType<InvalidOperationException>(failed.Entries[1]).Message);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Lost_from_an_older_run_is_ignored_after_restart()
    {
        await using SessionFixture f = new();
        using var failed = new Collector<Exception>();
        f.Session.Failed += (_, e) => failed.Add(e);

        await f.Session.StartAsync();
        EventHandler<string>? oldRunLoss = f.EnglishSource.LostHandler;
        Assert.NotNull(oldRunLoss);
        await f.Session.StopAsync();

        await f.Session.StartAsync();

        // Replay the delegate captured before the stop. It belongs to the old
        // run even though the source has since subscribed the new run's handler.
        oldRunLoss!.Invoke(f.EnglishSource, "old run loss");
        f.SpanishSource.RaiseLost("current run loss");
        await failed.WaitForCount(1, WaitTimeout);

        Assert.Equal("current run loss",
            Assert.IsType<InvalidOperationException>(failed.Entries[0]).Message);
        await f.Session.StopAsync();
        Assert.Single(failed.Entries);
    }

    [Fact]
    public async Task Failed_handler_can_wait_for_StopAsync_after_Lost()
    {
        await using SessionFixture f = new();
        var handlerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failure = null;
        f.Session.Failed += (_, exception) =>
        {
            failure = exception;
            try
            {
                // This deliberately blocks the Failed handler thread. It only
                // completes without deadlock when Lost raised Failed via Task.Run.
                f.Session.StopAsync().WaitAsync(WaitTimeout).GetAwaiter().GetResult();
                handlerDone.TrySetResult();
            }
            catch (Exception error)
            {
                handlerDone.TrySetException(error);
            }
        };

        await f.Session.StartAsync();
        f.EnglishSource.RaiseLost("source ended");
        await handlerDone.Task.WaitAsync(WaitTimeout);

        Assert.Equal("source ended", Assert.IsType<InvalidOperationException>(failure).Message);
        Assert.True(f.EnglishSource.Stopped);
        Assert.True(f.SpanishSource.Stopped);
    }

    [Fact]
    public async Task Failed_handler_can_wait_for_DisposeAsync_after_Lost()
    {
        SessionFixture f = new();
        var handlerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Session.Failed += (_, _) =>
        {
            try
            {
                f.Session.DisposeAsync().AsTask().WaitAsync(WaitTimeout).GetAwaiter().GetResult();
                handlerDone.TrySetResult();
            }
            catch (Exception error)
            {
                handlerDone.TrySetException(error);
            }
        };

        await f.Session.StartAsync();
        f.SpanishSource.RaiseLost("source ended");
        await handlerDone.Task.WaitAsync(WaitTimeout);

        Assert.True(f.EnglishSource.Disposed);
        Assert.True(f.SpanishSource.Disposed);
    }

    // ------------------------------------------------------------------
    // Pending preview translations.
    // ------------------------------------------------------------------

    [Fact]
    public async Task PendingTranslation_is_raised_for_the_current_preview()
    {
        await using SessionFixture f = new(withPreviews: true);
        f.Session.Mode = LanguageMode.Automatic;
        using var translated = new Collector<PendingTranslation>();
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);

        await f.EnglishPreview!.Provider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("Hola"));

        await translated.WaitForCount(1, WaitTimeout);
        Assert.Equal(SpokenLanguage.English, translated.Entries[0].Language);
        Assert.Equal("Hola", translated.Entries[0].Translation);
        await f.Session.StopAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Preview_waits_for_the_matching_pipeline_preload(bool englishDirection)
    {
        await using SessionFixture f = new(
            withPreviews: true,
            gateEnglishPreload: englishDirection,
            gateSpanishPreload: !englishDirection);
        PreviewFixture gatedPreview = englishDirection ? f.EnglishPreview! : f.SpanishPreview!;
        PreviewFixture otherPreview = englishDirection ? f.SpanishPreview! : f.EnglishPreview!;
        FakeSource source = englishDirection ? f.EnglishSource : f.SpanishSource;
        FakePreloadableProvider preload = englishDirection
            ? f.EnglishPipeline.PreloadProvider!
            : f.SpanishPipeline.PreloadProvider!;
        SpokenLanguage language = englishDirection ? SpokenLanguage.English : SpokenLanguage.Spanish;
        string text = englishDirection ? "Hello there friend" : "Buenos dias amigo";
        f.Session.Mode = LanguageMode.Automatic;
        using var pending = new Collector<PendingCaption>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);

        await f.Session.StartAsync();
        await preload.PreloadEntered.WaitAsync(WaitTimeout);
        f.Clock.Advance(1.5);
        source.Raise(Snapshot(language, text, f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(1, WaitTimeout);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            gatedPreview.Provider.WaitForRequestCount(1, TimeSpan.FromMilliseconds(100)));
        Assert.Empty(gatedPreview.Provider.Requests);
        Assert.Empty(otherPreview.Provider.Requests);

        preload.CompletePreload();
        await gatedPreview.Provider.WaitForRequestCount(1, WaitTimeout);
        Assert.Equal(text, gatedPreview.Provider.Requests[0].Request.Text);
        gatedPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Preview_answer_for_a_finished_sentence_is_not_raised()
    {
        await using SessionFixture f = new(withPreviews: true);
        f.Session.Mode = LanguageMode.Automatic;
        using var accepted = new Collector<AcceptedSentence>();
        using var translated = new Collector<PendingTranslation>();
        f.Session.SentenceAccepted += (_, e) => accepted.Add(e);
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        // Hold the worker in the first PendingChanged callback. The accepted
        // snapshot is then queued before the preview answer, so the answer is
        // processed only after the sentence has invalidated its generation.
        var workerBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int blockFirstPending = 1;
        f.Session.PendingChanged += (_, _) =>
        {
            if (Interlocked.CompareExchange(ref blockFirstPending, 0, 1) == 1)
            {
                workerBlocked.TrySetResult();
                releaseWorker.Task.GetAwaiter().GetResult();
            }
        };

        await f.Session.StartAsync();
        var previewRaised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.EnglishPreview!.Translator.Translated += (_, _) => previewRaised.TrySetResult();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await workerBlocked.Task.WaitAsync(WaitTimeout);
        await f.EnglishPreview.Provider.WaitForRequestCount(1, WaitTimeout);

        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        f.EnglishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("late"));
        await previewRaised.Task.WaitAsync(WaitTimeout);
        releaseWorker.TrySetResult();

        await accepted.WaitForCount(1, WaitTimeout);
        await f.Session.StopAsync();
        Assert.False(translated.Collected);
    }

    [Fact]
    public async Task Language_change_uses_the_other_preview()
    {
        await using SessionFixture f = new(withPreviews: true);
        f.Session.Mode = LanguageMode.Automatic;
        using var translated = new Collector<PendingTranslation>();
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await f.EnglishPreview!.Provider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("Hola"));
        await translated.WaitForCount(1, WaitTimeout);

        f.Clock.Advance(1.5);
        f.SpanishSource.Raise(Snapshot(SpokenLanguage.Spanish, "Buenos dias amigo", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await f.SpanishPreview!.Provider.WaitForRequestCount(1, WaitTimeout);
        f.SpanishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("Good morning friend"));

        await translated.WaitForCount(2, WaitTimeout);
        Assert.Equal(SpokenLanguage.Spanish, translated.Entries[1].Language);
        Assert.Equal("Good morning friend", translated.Entries[1].Translation);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task No_PendingTranslation_is_raised_after_stop()
    {
        await using SessionFixture f = new(withPreviews: true);
        using var translated = new Collector<PendingTranslation>();
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        await f.Session.StartAsync();
        var previewRaised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.SpanishPreview!.Translator.Translated += (_, _) => previewRaised.TrySetResult();
        await f.Session.StopAsync();

        // The session has unsubscribed, so even a newly produced preview
        // answer cannot reach PendingTranslated after the stop has returned.
        f.SpanishPreview.Translator.Update(0, "after stop words");
        await f.SpanishPreview.Provider.WaitForRequestCount(1, WaitTimeout);
        f.SpanishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("too late"));
        await previewRaised.Task.WaitAsync(WaitTimeout);
        Assert.False(translated.Collected);
    }

    [Fact]
    public async Task Session_without_previews_keeps_pending_caption_behavior()
    {
        await using SessionFixture f = new();
        using var pending = new Collector<PendingCaption>();
        using var translated = new Collector<PendingTranslation>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(1, WaitTimeout);
        Assert.Equal("Hello there friend", pending.Entries[0].Text);

        await f.Session.StopAsync();
        Assert.False(translated.Collected);
    }

    [Fact]
    public async Task SetEngineHiddenAsync_forwards_throughout_session_lifecycle()
    {
        await using SessionFixture f = new();

        await f.Session.SetEngineHiddenAsync(true);
        Assert.Equal(new[] { true }, f.EnglishSource.HiddenRequests);
        Assert.Equal(new[] { true }, f.SpanishSource.HiddenRequests);

        await f.Session.StartAsync();
        await f.Session.SetEngineHiddenAsync(false);
        Assert.Equal(new[] { true, false }, f.EnglishSource.HiddenRequests);
        Assert.Equal(new[] { true, false }, f.SpanishSource.HiddenRequests);

        await f.Session.StopAsync();
        await f.Session.SetEngineHiddenAsync(true);
        Assert.Equal(new[] { true, false, true }, f.EnglishSource.HiddenRequests);
        Assert.Equal(new[] { true, false, true }, f.SpanishSource.HiddenRequests);
    }

    [Fact]
    public async Task SetEngineHiddenAsync_ignores_failures_and_still_calls_both_sources()
    {
        await using SessionFixture f = new();
        f.EnglishSource.HiddenShouldFail = true;

        await f.Session.SetEngineHiddenAsync(false);

        Assert.Equal(new[] { false }, f.EnglishSource.HiddenRequests);
        Assert.Equal(new[] { false }, f.SpanishSource.HiddenRequests);

        f.EnglishSource.HiddenShouldFail = false;
        f.SpanishSource.HiddenShouldFail = true;
        await f.Session.SetEngineHiddenAsync(true);

        Assert.Equal(new[] { false, true }, f.EnglishSource.HiddenRequests);
        Assert.Equal(new[] { false, true }, f.SpanishSource.HiddenRequests);
    }

    // ------------------------------------------------------------------
    // TranslationEnabled: original-only captions and runtime switching.
    // ------------------------------------------------------------------

    [Fact]
    public async Task Translation_is_enabled_by_default()
    {
        await using SessionFixture f = new();
        Assert.True(f.Session.TranslationEnabled);
    }

    [Fact]
    public async Task Started_with_translation_off_raises_text_without_requests_or_preloads()
    {
        await using SessionFixture f = new(
            withPreviews: true,
            gateEnglishPreload: true,
            gateSpanishPreload: true);
        f.Session.TranslationEnabled = false;
        using var accepted = new Collector<AcceptedSentence>();
        using var pending = new Collector<PendingCaption>();
        using var translated = new Collector<PendingTranslation>();
        f.Session.SentenceAccepted += (_, e) => accepted.Add(e);
        f.Session.PendingChanged += (_, e) => pending.Add(e);
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        await f.Session.StartAsync();
        Assert.True(f.EnglishPipeline.Pipeline.IsPaused);
        Assert.True(f.SpanishPipeline.Pipeline.IsPaused);

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await accepted.WaitForCount(1, WaitTimeout);
        await pending.WaitForCount(1, WaitTimeout);

        Assert.False(accepted.Entries[0].WillTranslate);
        Assert.Contains(pending.Entries, e => e.Text.Length > 0);
        Assert.Empty(f.EnglishProvider.Requests);
        Assert.Empty(f.SpanishProvider.Requests);
        Assert.Empty(f.EnglishPreview!.Provider.Requests);
        Assert.Empty(f.SpanishPreview!.Provider.Requests);
        Assert.False(translated.Collected);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.EnglishPipeline.PreloadProvider!.PreloadEntered.WaitAsync(TimeSpan.FromMilliseconds(50)));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.SpanishPipeline.PreloadProvider!.PreloadEntered.WaitAsync(TimeSpan.FromMilliseconds(50)));

        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Started_with_translation_off_does_not_send_pending_text_to_previews()
    {
        await using SessionFixture f = new(withPreviews: true);
        f.Session.TranslationEnabled = false;
        using var pending = new Collector<PendingCaption>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);

        await f.Session.StartAsync();

        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(1, WaitTimeout);

        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend again", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(2, WaitTimeout);

        Assert.Contains(pending.Entries, e =>
            e.Language == SpokenLanguage.English && e.Text == "Hello there friend");
        Assert.Contains(pending.Entries, e =>
            e.Language == SpokenLanguage.English && e.Text == "Hello there friend again");
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.EnglishPreview!.Provider.WaitForRequestCount(1, TimeSpan.FromMilliseconds(50)));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.SpanishPreview!.Provider.WaitForRequestCount(1, TimeSpan.FromMilliseconds(50)));

        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Switching_off_skips_the_next_sentence_but_finishes_an_earlier_one()
    {
        await using SessionFixture f = new();
        f.Session.Mode = LanguageMode.Automatic;
        using var accepted = new Collector<AcceptedSentence>();
        var secondAccepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Session.SentenceAccepted += (_, e) =>
        {
            accepted.Add(e);
            if (e.Segment.Text == NeutralText)
            {
                secondAccepted.TrySetResult();
            }
        };

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);

        f.Session.TranslationEnabled = false;
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, NeutralText, f.Clock.NowUtc));
        f.Clock.Advance(2);
        await secondAccepted.Task.WaitAsync(WaitTimeout);
        Assert.True(accepted.Entries[0].WillTranslate);
        Assert.False(accepted.Entries.Single(e => e.Segment.Text == NeutralText).WillTranslate);

        // The request that was already in the pipeline still completes after
        // translation was switched off.
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);
        Assert.Equal(EnglishSentence, f.EnglishCollector.Entries[0].Source.Text);

        // The sentence accepted while off was never enqueued.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.EnglishProvider.WaitForRequestCount(2, TimeSpan.FromMilliseconds(50)));
        Assert.Single(f.EnglishProvider.Requests);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Switching_off_drops_a_preview_answer_that_is_already_queued()
    {
        await using SessionFixture f = new(withPreviews: true);
        f.Session.Mode = LanguageMode.Automatic;
        using var pending = new Collector<PendingCaption>();
        using var translated = new Collector<PendingTranslation>();
        f.Session.PendingChanged += (_, e) => pending.Add(e);
        f.Session.PendingTranslated += (_, e) => translated.Add(e);

        // Hold the session worker in its first pending callback. The preview
        // request can then finish and enqueue its answer while the worker is
        // unable to apply the new TranslationEnabled value.
        var workerBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWorker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int blockFirstPending = 1;
        f.Session.PendingChanged += (_, _) =>
        {
            if (Interlocked.CompareExchange(ref blockFirstPending, 0, 1) == 1)
            {
                workerBlocked.TrySetResult();
                releaseWorker.Task.GetAwaiter().GetResult();
            }
        };

        await f.Session.StartAsync();
        var previewRaised = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.EnglishPreview!.Translator.Translated += (_, _) => previewRaised.TrySetResult();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await workerBlocked.Task.WaitAsync(WaitTimeout);
        await f.EnglishPreview.Provider.WaitForRequestCount(1, WaitTimeout);

        f.Session.TranslationEnabled = false;
        f.EnglishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("late"));
        await previewRaised.Task.WaitAsync(WaitTimeout);
        releaseWorker.TrySetResult();

        // A later pending event is queued behind the preview answer. Once it
        // is observed, the answer has been processed and must have been dropped.
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend again", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(2, WaitTimeout);
        Assert.False(translated.Collected);
        await f.Session.StopAsync();
    }

    [Fact]
    public async Task Switching_on_resumes_preload_and_previews_current_pending_text()
    {
        await using SessionFixture f = new(withPreviews: true, gateEnglishPreload: true);
        f.Session.TranslationEnabled = false;
        f.Session.Mode = LanguageMode.Automatic;
        using var pending = new Collector<PendingCaption>();
        using var translated = new Collector<PendingTranslation>();
        var sentenceAccepted = new TaskCompletionSource<AcceptedSentence>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Session.PendingChanged += (_, e) => pending.Add(e);
        f.Session.PendingTranslated += (_, e) => translated.Add(e);
        f.Session.SentenceAccepted += (_, e) =>
        {
            if (e.Segment.Text == EnglishSentence)
            {
                sentenceAccepted.TrySetResult(e);
            }
        };

        await f.Session.StartAsync();
        f.Clock.Advance(1.5);
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, "Hello there friend", f.Clock.NowUtc));
        f.Clock.Advance(0.05);
        await pending.WaitForCount(1, WaitTimeout);
        Assert.Empty(f.EnglishPreview!.Provider.Requests);

        // A tick applies the change without advancing the tracker's fake time,
        // so the partial sentence remains the current pending text.
        f.Session.TranslationEnabled = true;
        FakePreloadableProvider preload = f.EnglishPipeline.PreloadProvider!;
        await preload.PreloadEntered.WaitAsync(WaitTimeout);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            f.EnglishPreview.Provider.WaitForRequestCount(1, TimeSpan.FromMilliseconds(50)));

        preload.CompletePreload();
        await f.EnglishPreview.Provider.WaitForRequestCount(1, WaitTimeout);
        Assert.Equal("Hello there friend", f.EnglishPreview.Provider.Requests[0].Request.Text);
        f.EnglishPreview.Provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("Hola"));
        await translated.WaitForCount(1, WaitTimeout);

        // The next accepted sentence uses translation again. The pending
        // partial sentence is delivered first when the new snapshot replaces
        // it, so release that request before checking the new sentence.
        f.EnglishSource.Raise(Snapshot(SpokenLanguage.English, EnglishSentence, f.Clock.NowUtc));
        f.Clock.Advance(2);
        AcceptedSentence accepted = await sentenceAccepted.Task.WaitAsync(WaitTimeout);
        Assert.True(accepted.WillTranslate);
        await f.EnglishProvider.WaitForRequestCount(1, WaitTimeout);
        f.EnglishProvider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("partial"));
        await f.EnglishCollector.WaitForCount(1, WaitTimeout);
        await f.EnglishProvider.WaitForRequestCount(2, WaitTimeout);
        Assert.Equal(EnglishSentence, f.EnglishProvider.Requests[1].Request.Text);
        f.EnglishProvider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("translated"));
        await f.EnglishCollector.WaitForCount(2, WaitTimeout);
        Assert.Equal(EnglishSentence, f.EnglishCollector.Entries[1].Source.Text);
        await f.Session.StopAsync();
    }

    // ==================================================================
    // Fixture and fakes.
    // ==================================================================

    private sealed class SessionFixture : IAsyncDisposable
    {
        public FakeTimeProvider Clock { get; }

        public FakeSource EnglishSource { get; } = new(EnglishWorkerId);

        public FakeSource SpanishSource { get; } = new(SpanishWorkerId);

        /// <summary>The source whose StartAsync throws (the Spanish one here).</summary>
        public FakeSource FailingSource => SpanishSource;

        public PipelineFixture EnglishPipeline { get; }

        public PipelineFixture SpanishPipeline { get; }

        public PreviewFixture? EnglishPreview { get; }

        public PreviewFixture? SpanishPreview { get; }

        public FakeProvider EnglishProvider => EnglishPipeline.Provider;

        public FakeProvider SpanishProvider => SpanishPipeline.Provider;

        public ConversationTracker Tracker { get; } = new(SmallOptions);

        public CaptionSession Session { get; }

        public Collector<TranslatedSegment> EnglishCollector { get; } = new();

        public Collector<TranslatedSegment> SpanishCollector { get; } = new();

        public List<PendingCaption> PendingEvents { get; } = [];

        /// <param name="clockStartUtc">
        /// The clock's start time. Defaults to <see cref="SessionStartUtc"/>;
        /// a test can pass a time near <see cref="DateTime.MinValue"/> to make
        /// the picker's evidence windows underflow inside the worker.
        /// </param>
        public SessionFixture(
            DateTime? clockStartUtc = null,
            bool withPreviews = false,
            bool gateEnglishPreload = false,
            bool gateSpanishPreload = false)
        {
            Clock = new FakeTimeProvider(clockStartUtc);
            EnglishPipeline = new PipelineFixture(
                SpokenLanguage.English, SpokenLanguage.Spanish, gateEnglishPreload);
            SpanishPipeline = new PipelineFixture(
                SpokenLanguage.Spanish, SpokenLanguage.English, gateSpanishPreload);
            if (withPreviews)
            {
                EnglishPreview = new PreviewFixture(SpokenLanguage.English);
                SpanishPreview = new PreviewFixture(SpokenLanguage.Spanish);
            }

            Session = new CaptionSession(
                EnglishSource, SpanishSource,
                EnglishPipeline.Pipeline, SpanishPipeline.Pipeline,
                Tracker, Clock, TickInterval,
                EnglishPreview?.Translator, SpanishPreview?.Translator);
            Session.SentenceTranslated += (_, e) =>
            {
                if (e.Source.WorkerId == EnglishWorkerId)
                {
                    EnglishCollector.Add(e);
                }
                else
                {
                    SpanishCollector.Add(e);
                }
            };
            Session.PendingChanged += (_, e) => PendingEvents.Add(e);
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
        }
    }

    private sealed class PreviewFixture
    {
        public FakeProvider Provider { get; } = new();

        public PreviewTranslator Translator { get; }

        public PreviewFixture(SpokenLanguage language)
        {
            Translator = new PreviewTranslator(
                Provider,
                language.ToString(),
                language == SpokenLanguage.English ? "Spanish" : "English",
                TimeProvider.System,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(5),
                1,
                TimeSpan.Zero);
        }
    }

    private sealed class PipelineFixture
    {
        public FakeProvider Provider { get; }

        public FakePreloadableProvider? PreloadProvider { get; }

        public TranslationPipeline Pipeline { get; }

        public PipelineFixture(SpokenLanguage from, SpokenLanguage to, bool gatePreload = false)
        {
            TranslationPipelineOptions options = new(from.ToString(), to.ToString());
            if (gatePreload)
            {
                PreloadProvider = new FakePreloadableProvider();
                Provider = PreloadProvider.Provider;
                Pipeline = new TranslationPipeline(PreloadProvider, options);
            }
            else
            {
                Provider = new FakeProvider();
                Pipeline = new TranslationPipeline(Provider, options);
            }
        }
    }

    private sealed class FakePreloadableProvider : ITranslationProvider, IPreloadableProvider
    {
        private readonly FakeProvider _provider = new();
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeProvider Provider => _provider;

        public Task PreloadEntered => _entered.Task;

        public Task<TranslationResult> TranslateAsync(
            TranslationRequest request, CancellationToken cancellationToken = default) =>
            _provider.TranslateAsync(request, cancellationToken);

        public async Task PreloadAsync(CancellationToken cancellationToken)
        {
            _entered.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
        }

        public void CompletePreload() => _release.TrySetResult();
    }

    /// <summary>
    /// A caption source the test drives: Raise fires SnapshotObserved with
    /// the given snapshot. Start can be made to throw or to wait on a gate
    /// (<see cref="ArmStartGate"/>), Stop can be made to throw, and every
    /// stop that succeeds is counted (<see cref="StopCount"/>).
    /// </summary>
    private sealed class FakeSource : ICaptionSource
    {
        private readonly object _lock = new();
        private TaskCompletionSource _startEntered = NewGate();

        // Completed by default: an ungated start never waits. ArmStartGate
        // replaces it with an incomplete gate the test releases later.
        private TaskCompletionSource _startRelease = CompletedGate();

        private TaskCompletionSource _stopEntered = CompletedGate();
        private TaskCompletionSource _stopRelease = CompletedGate();

        public string WorkerId { get; }

        public event EventHandler<CaptionSnapshot>? SnapshotObserved;

        public event EventHandler<string>? Lost;

        /// <summary>The currently subscribed loss handlers, for replay tests.</summary>
        public EventHandler<string>? LostHandler => Lost;

        public bool Started { get; private set; }

        public bool Stopped { get; private set; }

        public bool Disposed { get; private set; }

        public bool StartShouldFail { get; set; }

        public bool StopShouldFail { get; set; }

        public int StopCount { get; private set; }

        public List<bool> HiddenRequests { get; } = [];

        public bool HiddenShouldFail { get; set; }

        /// <summary>Completes when a gated StartAsync has been entered.</summary>
        public Task StartEntered => _startEntered.Task;

        /// <summary>The gate a gated StartAsync waits on.</summary>
        public Task StartRelease => _startRelease.Task;

        /// <summary>Completes when a gated StopAsync has been entered.</summary>
        public Task StopEntered => _stopEntered.Task;

        /// <summary>The gate a gated StopAsync waits on.</summary>
        public Task StopRelease => _stopRelease.Task;

        public FakeSource(string workerId) => WorkerId = workerId;

        private static TaskCompletionSource NewGate() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private static TaskCompletionSource CompletedGate()
        {
            TaskCompletionSource tcs = NewGate();
            tcs.SetResult();
            return tcs;
        }

        /// <summary>
        /// Makes the next StartAsync signal <see cref="StartEntered"/> and
        /// then wait until <see cref="ReleaseStart"/> is called.
        /// </summary>
        public void ArmStartGate()
        {
            lock (_lock)
            {
                _startEntered = NewGate();
                _startRelease = NewGate();
            }
        }

        /// <summary>Releases a gated start.</summary>
        public void ReleaseStart()
        {
            lock (_lock)
            {
                _startRelease.TrySetResult();
            }
        }

        /// <summary>Makes the next StopAsync signal and then wait on a gate.</summary>
        public void ArmStopGate()
        {
            lock (_lock)
            {
                _stopEntered = NewGate();
                _stopRelease = NewGate();
            }
        }

        /// <summary>Releases a gated stop.</summary>
        public void ReleaseStop()
        {
            lock (_lock)
            {
                _stopRelease.TrySetResult();
            }
        }

        public void Raise(CaptionSnapshot snapshot) => SnapshotObserved?.Invoke(this, snapshot);

        public void RaiseLost(string text) => Lost?.Invoke(this, text);

        public async Task StartAsync(CancellationToken cancellationToken = default)
        {
            if (StartShouldFail)
            {
                throw new InvalidOperationException("source failed to start");
            }

            Task release;
            lock (_lock)
            {
                release = _startRelease.Task;
                _startEntered.TrySetResult();
            }

            // A no-op when the gate is not armed (already completed); a gated
            // start waits here until the test releases it.
            await release.ConfigureAwait(false);
            Started = true;
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (StopShouldFail)
            {
                throw new InvalidOperationException("source failed to stop");
            }

            Task release;
            lock (_lock)
            {
                release = _stopRelease.Task;
                _stopEntered.TrySetResult();
            }

            await release.ConfigureAwait(false);
            Stopped = true;
            StopCount++;
        }

        public Task SetEngineHiddenAsync(bool hidden)
        {
            HiddenRequests.Add(hidden);
            return HiddenShouldFail
                ? Task.FromException(new InvalidOperationException("source failed to set visibility"))
                : Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// A controllable translation provider: every request waits on a gate
    /// the test completes, so request arrival and completion are explicit.
    /// Count waiters registered before a request arrives are signalled when
    /// it does. With <see cref="IgnoreCancellation"/> the request ignores
    /// the cancellation token until the test releases it.
    /// </summary>
    private sealed class FakeProvider : ITranslationProvider
    {
        private readonly object _lock = new();
        private readonly List<(TranslationRequest Request, TaskCompletionSource<TranslationResult> Completion)> _pending = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public IReadOnlyList<(TranslationRequest Request, TaskCompletionSource<TranslationResult> Completion)> Requests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _pending];
                }
            }
        }

        public bool IgnoreCancellation { get; set; }

        public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
        {
            var tcs = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                _pending.Add((request, tcs));
                NotifyWaitersLocked();
            }

            if (IgnoreCancellation)
            {
                // Ignore the token entirely; the caller releases the gate.
                return tcs.Task;
            }

            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return tcs.Task;
        }

        public Task WaitForRequestCount(int count, TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_pending.Count >= count)
                {
                    tcs.SetResult();
                }
                else
                {
                    _waiters.Add((count, tcs));
                }
            }

            return tcs.Task.WaitAsync(timeout);
        }

        private void NotifyWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_pending.Count >= _waiters[i].Count)
                {
                    _waiters[i].Gate.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }
    }

    /// <summary>A fake clock: Advance moves "now" forward.</summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        // Starts at a realistic UTC date, not DateTime.MinValue: the picker's
        // evidence windows subtract from "now", which would underflow
        // DateTime.MinValue and throw inside the session's worker. The
        // optional start lets a test build that underflow on purpose.
        private DateTime _utcNow;

        public FakeTimeProvider(DateTime? startUtc = null) => _utcNow = startUtc ?? SessionStartUtc;

        public DateTime NowUtc => _utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(double seconds) => _utcNow = _utcNow.AddSeconds(seconds);
    }

    /// <summary>Collects events of one kind and signals waiters.</summary>
    private sealed class Collector<T> : IDisposable
    {
        private readonly List<T> _entries = [];
        private readonly object _lock = new();
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public IReadOnlyList<T> Entries
        {
            get
            {
                lock (_lock)
                {
                    return [.. _entries];
                }
            }
        }

        public bool Collected
        {
            get
            {
                lock (_lock)
                {
                    return _entries.Count > 0;
                }
            }
        }

        public void Add(T entry)
        {
            lock (_lock)
            {
                _entries.Add(entry);
                NotifyWaitersLocked();
            }
        }

        public Task WaitForCount(int count, TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                if (_entries.Count >= count)
                {
                    tcs.SetResult();
                }
                else
                {
                    _waiters.Add((count, tcs));
                }
            }

            return tcs.Task.WaitAsync(timeout);
        }

        private void NotifyWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_entries.Count >= _waiters[i].Count)
                {
                    _waiters[i].Gate.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                foreach ((int _, TaskCompletionSource gate) in _waiters)
                {
                    gate.TrySetResult();
                }

                _waiters.Clear();
            }
        }
    }

}