using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="TranslationPipeline"/>: one request at a time,
/// results in arrival order with the same source instance, the context of
/// successful exchanges only (capped, oldest first), failures and provider
/// exceptions reported without ending the worker, and the start/stop/dispose
/// semantics. Every test waits on a <see cref="TaskCompletionSource{TResult}"/>
/// with a 5 second timeout; none of them sleeps.
/// </summary>
public class TranslationPipelineTests
{
    private const string WorkerId = "worker-1";
    private const string SourceLanguage = "English";
    private const string TargetLanguage = "Spanish";
    private static readonly DateTime CompletedAt = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TranslationPipelineOptions Options = new(SourceLanguage, TargetLanguage);

    private static CaptionSegment Seg(int number) => new(WorkerId, $"text {number}", CompletedAt);

    // ---- the constructor and starting ----

    [Fact]
    public void Enqueue_BeforeStart_ReturnsFalse()
    {
        var pipeline = new TranslationPipeline(new FakeProvider(), Options);

        Assert.False(pipeline.Enqueue(Seg(1)));
    }

    [Fact]
    public async Task Start_Twice_ThrowsInvalidOperationException()
    {
        var pipeline = new TranslationPipeline(new FakeProvider(), Options);
        pipeline.Start();
        try
        {
            Assert.Throws<InvalidOperationException>(() => pipeline.Start());
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_WhenNeverStarted_DoesNothing()
    {
        var pipeline = new TranslationPipeline(new FakeProvider(), Options);

        await pipeline.StopAsync(); // must not throw
    }

    // ---- ordering, one request at a time, same source instance ----

    [Fact]
    public async Task SegmentsEnqueuedWhileOneIsBlocked_OneRequestAtATime_InOrder_SameSourceInstance()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            CaptionSegment a = Seg(1);
            CaptionSegment b = Seg(2);
            CaptionSegment c = Seg(3);
            Assert.True(pipeline.Enqueue(a));
            Assert.True(pipeline.Enqueue(b));
            Assert.True(pipeline.Enqueue(c));

            // Only the first segment is being translated; the others wait.
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            Assert.Single(provider.Requests);
            Assert.Equal("text 1", provider.Requests[0].Request.Text);

            provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            Assert.Equal(2, provider.Requests.Count); // the third still waits

            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await provider.WaitForRequestCount(3).WaitAsync(WaitTimeout);

            provider.Requests[2].Completion.TrySetResult(TranslationResult.Ok("three"));
            await results.WaitForCount(3).WaitAsync(WaitTimeout);

            // Every segment got exactly one result, in arrival order, with
            // the very same source instance.
            IReadOnlyList<TranslatedSegment> all = results.Results;
            Assert.Equal(3, all.Count);
            Assert.Same(a, all[0].Source);
            Assert.Same(b, all[1].Source);
            Assert.Same(c, all[2].Source);
            Assert.Equal(["one", "two", "three"], all.Select(r => r.Translation));
            Assert.All(all, r => Assert.Null(r.Error));

            // Each request carried the configured languages.
            Assert.All(
                provider.Requests,
                p =>
                {
                    Assert.Equal(SourceLanguage, p.Request.SourceLanguage);
                    Assert.Equal(TargetLanguage, p.Request.TargetLanguage);
                });
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    // ---- context ----

    [Fact]
    public async Task Context_LastSuccessfulPairs_OldestFirst_Capped_FailuresExcluded()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options); // ContextSize defaults to 4
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            for (int i = 1; i <= 7; i++)
            {
                Assert.True(pipeline.Enqueue(Seg(i)));
            }

            // The expected context of each request: the last up to 4
            // successful pairs, oldest first. Segment 2 fails, so it never
            // appears; segment 7's request shows the oldest pair trimmed.
            TranslationContextItem[][] expected =
            [
                [],
                [new("text 1", "tr1")],
                [new("text 1", "tr1")], // segment 2 failed: nothing added
                [new("text 1", "tr1"), new("text 3", "tr3")],
                [new("text 1", "tr1"), new("text 3", "tr3"), new("text 4", "tr4")],
                [new("text 1", "tr1"), new("text 3", "tr3"), new("text 4", "tr4"), new("text 5", "tr5")],
                [new("text 3", "tr3"), new("text 4", "tr4"), new("text 5", "tr5"), new("text 6", "tr6")],
            ];

            for (int i = 0; i < 7; i++)
            {
                await provider.WaitForRequestCount(i + 1).WaitAsync(WaitTimeout);
                Assert.Equal(expected[i], provider.Requests[i].Request.Context);

                TranslationResult outcome = i == 1
                    ? TranslationResult.Fail("The provider said no.")
                    : TranslationResult.Ok($"tr{i + 1}");
                provider.Requests[i].Completion.TrySetResult(outcome);
                await results.WaitForCount(i + 1).WaitAsync(WaitTimeout);
            }

            IReadOnlyList<TranslatedSegment> all = results.Results;
            Assert.Equal("The provider said no.", all[1].Error);
            Assert.Null(all[1].Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Context_CustomSize_KeepsOnlyTheLastPairs()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(
            provider, new TranslationPipelineOptions(SourceLanguage, TargetLanguage, ContextSize: 2));
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            for (int i = 1; i <= 3; i++)
            {
                Assert.True(pipeline.Enqueue(Seg(i)));
                await provider.WaitForRequestCount(i).WaitAsync(WaitTimeout);

                TranslationContextItem[] expectedContext = i switch
                {
                    1 => [],
                    2 => [new("text 1", "tr1")],
                    _ => [new("text 1", "tr1"), new("text 2", "tr2")],
                };
                Assert.Equal(expectedContext, provider.Requests[i - 1].Request.Context);

                provider.Requests[i - 1].Completion.TrySetResult(TranslationResult.Ok($"tr{i}"));
            }

            await results.WaitForCount(3).WaitAsync(WaitTimeout);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    // ---- failures ----

    [Fact]
    public async Task FailedResult_RaisesTheError_AndTheNextSegmentIsStillTranslated()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            CaptionSegment first = Seg(1);
            CaptionSegment second = Seg(2);
            Assert.True(pipeline.Enqueue(first));
            Assert.True(pipeline.Enqueue(second));

            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Requests[0].Completion.TrySetResult(TranslationResult.Fail("The provider said no."));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await results.WaitForCount(2).WaitAsync(WaitTimeout);

            IReadOnlyList<TranslatedSegment> all = results.Results;
            Assert.Same(first, all[0].Source);
            Assert.Null(all[0].Translation);
            Assert.Equal("The provider said no.", all[0].Error);
            Assert.Same(second, all[1].Source);
            Assert.Equal("two", all[1].Translation);
            Assert.Null(all[1].Error);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProviderException_ReportsTheGenericError_AndTheWorkerContinues()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            CaptionSegment first = Seg(1);
            CaptionSegment second = Seg(2);
            Assert.True(pipeline.Enqueue(first));
            Assert.True(pipeline.Enqueue(second));

            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Requests[0].Completion.TrySetException(
                new InvalidOperationException("secret response body"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await results.WaitForCount(2).WaitAsync(WaitTimeout);

            IReadOnlyList<TranslatedSegment> all = results.Results;
            Assert.Same(first, all[0].Source);
            Assert.Null(all[0].Translation);
            Assert.Equal("The translation failed.", all[0].Error); // no caption text, no secrets
            Assert.Same(second, all[1].Source);
            Assert.Equal("two", all[1].Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task ProviderCancellationThatStopDidNotCause_ReportsTheGenericError_AndTheWorkerContinues()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Enqueue(Seg(1)));
            Assert.True(pipeline.Enqueue(Seg(2)));

            // The provider cancels on its own (e.g. an HTTP timeout): no
            // stop was requested, so this must not end the worker.
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Requests[0].Completion.TrySetException(new TaskCanceledException());
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await results.WaitForCount(2).WaitAsync(WaitTimeout);

            IReadOnlyList<TranslatedSegment> all = results.Results;
            Assert.Null(all[0].Translation);
            Assert.Equal("The translation failed.", all[0].Error);
            Assert.Equal("two", all[1].Translation);
            Assert.Null(all[1].Error);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task SubscriberException_DoesNotEndTheWorker()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.SegmentTranslated += (_, _) => throw new InvalidOperationException("subscriber broke");
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            // The worker is still alive: the next segment is translated too.
            Assert.True(pipeline.Enqueue(Seg(2)));
            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await results.WaitForCount(2).WaitAsync(WaitTimeout);

            Assert.Equal(["one", "two"], results.Results.Select(r => r.Translation));
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    // ---- stopping, restarting, disposing ----

    [Fact]
    public async Task StopAsync_DuringARequest_RaisesNothing_CanRunTwice_AndStartWorksAgain()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

            // Stop while the request is blocked: the provider ends through
            // its cancellation token and nothing is raised afterwards.
            await pipeline.StopAsync();
            await pipeline.StopAsync(); // twice is safe

            Assert.Empty(results.Results);
            Assert.False(pipeline.Enqueue(Seg(2))); // not running any more

            // Start works again, with a cleared context.
            pipeline.Start();
            Assert.True(pipeline.Enqueue(Seg(3)));
            await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            Assert.Empty(provider.Requests[1].Request.Context);
            provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("three"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);
            Assert.Equal("three", Assert.Single(results.Results).Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_TwiceWhileAStopIsInProgress_BothWaitForTheWorker()
    {
        var provider = new FakeProvider { IgnoreCancellation = true };
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

            Task first = pipeline.StopAsync();
            Task second = pipeline.StopAsync();

            // The provider ignores cancellation, so the worker is still
            // blocked: neither stop has completed yet.
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);

            // Release the blocked request; both stops now complete.
            provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await Task.WhenAll(first, second).WaitAsync(WaitTimeout);

            // The cancelled run raised nothing, and the pipeline is stopped.
            Assert.Empty(results.Results);
            Assert.False(pipeline.Enqueue(Seg(2)));
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_ThenStartThrowsObjectDisposed_AndEnqueueReturnsFalse()
    {
        var pipeline = new TranslationPipeline(new FakeProvider(), Options);

        await pipeline.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => pipeline.Start());
        Assert.False(pipeline.Enqueue(Seg(1)));
    }

    [Fact]
    public async Task DisposeAsync_StopsARunningPipeline()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }

        Assert.Empty(results.Results);
        Assert.Throws<ObjectDisposedException>(() => pipeline.Start());
    }

    // ---- preloading ----

    [Fact]
    public async Task Start_FirstSegmentWaitsForInitialPreload()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Assert.True(pipeline.Enqueue(Seg(1)));

            // The preload is still gated, so no translation request may arrive.
            await Assert.ThrowsAsync<TimeoutException>(() =>
                provider.Translations.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(50)));
            Assert.Empty(provider.Translations.Requests);

            provider.CompletePreload(0);
            await provider.Translations.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Translations.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);
            Assert.Equal("one", Assert.Single(results.Results).Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Preload_RepeatsOnFakeClock_AndDoesNotBlockLaterSegments()
    {
        var time = new FakeTimeProvider();
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options, time);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            provider.CompletePreload(0);
            await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.Translations.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Translations.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            time.Advance(TimeSpan.FromMinutes(4));
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);

            // The second preload is still gated; the next segment must not wait for it.
            Assert.True(pipeline.Enqueue(Seg(2)));
            await provider.Translations.WaitForRequestCount(2).WaitAsync(WaitTimeout);
            provider.Translations.Requests[1].Completion.TrySetResult(TranslationResult.Ok("two"));
            await results.WaitForCount(2).WaitAsync(WaitTimeout);
            Assert.Equal(["one", "two"], results.Results.Select(r => r.Translation));
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_DuringPreloadDelay_CancelsWaitAndPreventsAnotherPreload()
    {
        var time = new FakeTimeProvider();
        var provider = new FakePreloadableProvider();
        var pipeline = new TranslationPipeline(provider, Options, time);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

            await pipeline.StopAsync().WaitAsync(WaitTimeout);

            time.Advance(TimeSpan.FromMinutes(4));
            Assert.Single(provider.Preloads);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task PreloadException_DoesNotPreventTranslationOrStop()
    {
        var provider = new FakePreloadableProvider
        {
            PreloadException = new InvalidOperationException("preload failed"),
        };
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.Translations.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Translations.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await pipeline.StopAsync().WaitAsync(WaitTimeout);
            Assert.Equal("one", Assert.Single(results.Results).Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task StopAsync_WaitsForPreload_CancelsIt_AndAllowsRestart()
    {
        var time = new FakeTimeProvider();
        var provider = new FakePreloadableProvider
        {
            GatePreloads = true,
            IgnorePreloadCancellation = true,
        };
        var pipeline = new TranslationPipeline(provider, Options, time);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstStop = pipeline.StopAsync();
            Assert.False(firstStop.IsCompleted);
            Assert.True(provider.Preloads[0].CancellationToken.IsCancellationRequested);

            provider.CompletePreload(0);
            await firstStop.WaitAsync(WaitTimeout);

            pipeline.Start();
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);
            provider.CompletePreload(1);
            await pipeline.StopAsync().WaitAsync(WaitTimeout);
            Assert.Equal(2, provider.Preloads.Count);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_DuringPreload_CancelsItAndWaitsForCompletion()
    {
        var provider = new FakePreloadableProvider
        {
            GatePreloads = true,
            IgnorePreloadCancellation = true,
        };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);

            Task dispose = pipeline.DisposeAsync().AsTask();
            Assert.True(provider.Preloads[0].CancellationToken.IsCancellationRequested);
            Assert.False(dispose.IsCompleted);

            provider.CompletePreload(0);
            await dispose.WaitAsync(WaitTimeout);
        }
        finally
        {
            provider.CompletePreload(0);
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_IsIncompleteWhileGated_AndCompletesAfterIt()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstPreload = pipeline.FirstPreload;
            Assert.False(firstPreload.IsCompleted);

            provider.CompletePreload(0);
            await firstPreload.WaitAsync(WaitTimeout);
            Assert.True(firstPreload.IsCompleted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_CompletesAfterAFailingPreloadWithoutFaulting()
    {
        var provider = new FakePreloadableProvider
        {
            PreloadException = new InvalidOperationException("preload failed"),
        };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstPreload = pipeline.FirstPreload;
            await firstPreload.WaitAsync(WaitTimeout);

            Assert.True(firstPreload.IsCompleted);
            Assert.False(firstPreload.IsFaulted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_CompletesWhenStopCancelsAGatedPreload()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstPreload = pipeline.FirstPreload;
            Assert.False(firstPreload.IsCompleted);

            await pipeline.StopAsync().WaitAsync(WaitTimeout);
            await firstPreload.WaitAsync(WaitTimeout);
            Assert.True(firstPreload.IsCompleted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_CompletesOnStopEvenWhenProviderIgnoresCancellation()
    {
        var provider = new FakePreloadableProvider
        {
            GatePreloads = true,
            IgnorePreloadCancellation = true,
        };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstPreload = pipeline.FirstPreload;
            Task stop = pipeline.StopAsync();

            await firstPreload.WaitAsync(WaitTimeout);
            Assert.False(firstPreload.IsFaulted);
            Assert.False(stop.IsCompleted);
        }
        finally
        {
            provider.CompletePreload(0);
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_IsCompletedBeforeStart_AndWithoutPreloadSupport()
    {
        var pipeline = new TranslationPipeline(new FakeProvider(), Options);
        Assert.True(pipeline.FirstPreload.IsCompleted);

        pipeline.Start();
        try
        {
            Assert.True(pipeline.FirstPreload.IsCompleted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task FirstPreload_IsANewIncompleteTaskAfterRestart()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task firstRun = pipeline.FirstPreload;
            await pipeline.StopAsync().WaitAsync(WaitTimeout);
            Assert.True(firstRun.IsCompleted);

            pipeline.Start();
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);
            Task secondRun = pipeline.FirstPreload;
            Assert.NotSame(firstRun, secondRun);
            Assert.False(secondRun.IsCompleted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    // ---- pausing preloads ----

    [Fact]
    public async Task Paused_start_resume_preloads_and_segment_waits_for_current_gate()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.IsPaused = true;
        pipeline.Start();
        try
        {
            Task initial = pipeline.FirstPreload;
            Assert.False(initial.IsCompleted);
            await Assert.ThrowsAsync<TimeoutException>(() =>
                provider.WaitForPreloadCount(1).WaitAsync(TimeSpan.FromMilliseconds(50)));

            // The segment is already queued when resume replaces the gate. It
            // must follow the replacement rather than wait on the old task.
            Assert.True(pipeline.Enqueue(Seg(1)));
            pipeline.IsPaused = false;
            Task resumed = pipeline.FirstPreload;
            Assert.NotSame(initial, resumed);
            Assert.False(resumed.IsCompleted);
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);

            await Assert.ThrowsAsync<TimeoutException>(() =>
                provider.Translations.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(50)));
            provider.CompletePreload(0);
            await resumed.WaitAsync(WaitTimeout);
            await provider.Translations.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Translations.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);
            Assert.Equal("one", Assert.Single(results.Results).Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Paused_run_does_not_repeat_preload_on_fake_clock()
    {
        var time = new FakeTimeProvider();
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options, time);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task first = pipeline.FirstPreload;
            provider.CompletePreload(0);
            await first.WaitAsync(WaitTimeout);
            await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

            pipeline.IsPaused = true;
            time.Advance(TimeSpan.FromMinutes(4));
            await Assert.ThrowsAsync<TimeoutException>(() =>
                provider.WaitForPreloadCount(2).WaitAsync(TimeSpan.FromMilliseconds(50)));
            Assert.Single(provider.Preloads);

            pipeline.IsPaused = false;
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);
            provider.CompletePreload(1);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Resume_after_completed_preload_creates_new_gate_and_preload()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task first = pipeline.FirstPreload;
            provider.CompletePreload(0);
            await first.WaitAsync(WaitTimeout);

            pipeline.IsPaused = true;
            pipeline.IsPaused = false;
            Task resumed = pipeline.FirstPreload;
            Assert.NotSame(first, resumed);
            Assert.False(resumed.IsCompleted);
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);
            provider.CompletePreload(1);
            await resumed.WaitAsync(WaitTimeout);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Older_preload_does_not_complete_resume_gate()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task older = pipeline.FirstPreload;
            pipeline.IsPaused = true;
            pipeline.IsPaused = false;
            Task replacement = pipeline.FirstPreload;
            Assert.NotSame(older, replacement);

            provider.CompletePreload(0);
            await older.WaitAsync(WaitTimeout);
            Assert.False(replacement.IsCompleted);
            await provider.WaitForPreloadCount(2).WaitAsync(WaitTimeout);
            provider.CompletePreload(1);
            await replacement.WaitAsync(WaitTimeout);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Segment_translates_while_paused_after_first_preload()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.Start();
        try
        {
            await provider.WaitForPreloadCount(1).WaitAsync(WaitTimeout);
            Task first = pipeline.FirstPreload;
            provider.CompletePreload(0);
            await first.WaitAsync(WaitTimeout);
            pipeline.IsPaused = true;

            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.Translations.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Translations.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);
            Assert.Equal("one", Assert.Single(results.Results).Translation);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task Stop_while_paused_completes_FirstPreload_without_starting_preload()
    {
        var provider = new FakePreloadableProvider { GatePreloads = true };
        var pipeline = new TranslationPipeline(provider, Options);
        pipeline.IsPaused = true;
        pipeline.Start();
        try
        {
            Task first = pipeline.FirstPreload;
            Assert.False(first.IsCompleted);
            await pipeline.StopAsync().WaitAsync(WaitTimeout);
            await first.WaitAsync(WaitTimeout);
            Assert.True(first.IsCompleted);
            Assert.Empty(provider.Preloads);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    [Fact]
    public async Task IsPaused_has_no_effect_without_preload_support_and_survives_restart()
    {
        var provider = new FakeProvider();
        var pipeline = new TranslationPipeline(provider, Options);
        var results = new ResultCollector();
        pipeline.SegmentTranslated += (_, r) => results.Add(r);
        pipeline.IsPaused = true;
        Assert.True(pipeline.FirstPreload.IsCompleted);
        pipeline.Start();
        try
        {
            Assert.True(pipeline.FirstPreload.IsCompleted);
            Assert.True(pipeline.Enqueue(Seg(1)));
            await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
            provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("one"));
            await results.WaitForCount(1).WaitAsync(WaitTimeout);

            await pipeline.StopAsync();
            Assert.True(pipeline.IsPaused);
            pipeline.Start();
            Assert.True(pipeline.IsPaused);
            Assert.True(pipeline.FirstPreload.IsCompleted);
        }
        finally
        {
            await pipeline.DisposeAsync();
        }
    }

    // ---- helpers ----

    /// <summary>
    /// A provider whose every request waits on a <see cref="TaskCompletionSource{TResult}"/>
    /// the test completes, so request arrival and completion are explicit.
    /// Cancellation propagates as <see cref="OperationCanceledException"/>,
    /// like a real provider does.
    /// </summary>
    private sealed class FakeProvider : ITranslationProvider
    {
        private readonly object _sync = new();
        private readonly List<PendingRequest> _requests = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public IReadOnlyList<PendingRequest> Requests
        {
            get
            {
                lock (_sync)
                {
                    return _requests.ToArray();
                }
            }
        }

        /// <summary>
        /// When true, requests ignore cancellation until the test releases
        /// them, so a stop cannot complete while the provider is blocked.
        /// </summary>
        public bool IgnoreCancellation { get; init; }

        public async Task<TranslationResult> TranslateAsync(
            TranslationRequest request, CancellationToken cancellationToken = default)
        {
            PendingRequest pending = new(request);
            lock (_sync)
            {
                _requests.Add(pending);
                NotifyWaitersLocked();
            }

            if (IgnoreCancellation)
            {
                return await pending.Completion.Task.ConfigureAwait(false);
            }

            return await pending.Completion.Task.WaitAsync(cancellationToken);
        }

        /// <summary>Completes when at least <paramref name="count"/> requests have arrived.</summary>
        public Task WaitForRequestCount(int count)
        {
            lock (_sync)
            {
                if (_requests.Count >= count)
                {
                    return Task.CompletedTask;
                }

                TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, gate));
                return gate.Task;
            }
        }

        private void NotifyWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_requests.Count >= _waiters[i].Count)
                {
                    _waiters[i].Gate.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }

        /// <summary>One arrived request, waiting for the test to decide its outcome.</summary>
        public sealed record PendingRequest(TranslationRequest Request)
        {
            public TaskCompletionSource<TranslationResult> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>A translation provider with independently controlled preload attempts.</summary>
    private sealed class FakePreloadableProvider : ITranslationProvider, IPreloadableProvider
    {
        private readonly object _sync = new();
        private readonly List<PendingPreload> _preloads = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];
        private readonly FakeProvider _translations = new();

        public FakeProvider Translations => _translations;

        public bool GatePreloads { get; init; }

        public bool IgnorePreloadCancellation { get; init; }

        public Exception? PreloadException { get; init; }

        public IReadOnlyList<PendingPreload> Preloads
        {
            get
            {
                lock (_sync)
                {
                    return _preloads.ToArray();
                }
            }
        }

        public Task<TranslationResult> TranslateAsync(
            TranslationRequest request, CancellationToken cancellationToken = default) =>
            _translations.TranslateAsync(request, cancellationToken);

        public async Task PreloadAsync(CancellationToken cancellationToken)
        {
            PendingPreload pending = new(cancellationToken);
            lock (_sync)
            {
                _preloads.Add(pending);
                NotifyWaitersLocked();
            }

            if (PreloadException is not null)
            {
                throw PreloadException;
            }

            if (GatePreloads)
            {
                if (IgnorePreloadCancellation)
                {
                    await pending.Completion.Task.ConfigureAwait(false);
                }
                else
                {
                    await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public Task WaitForPreloadCount(int count)
        {
            lock (_sync)
            {
                if (_preloads.Count >= count)
                {
                    return Task.CompletedTask;
                }

                TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, gate));
                return gate.Task;
            }
        }

        public void CompletePreload(int index) => Preloads[index].Completion.TrySetResult();

        private void NotifyWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_preloads.Count >= _waiters[i].Count)
                {
                    _waiters[i].Gate.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }

        public sealed record PendingPreload(CancellationToken CancellationToken)
        {
            public TaskCompletionSource Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>A clock whose timers fire only when <see cref="Advance"/> is called.</summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _elapsedTicks;
        private int _timerCount;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _now;
            }
        }

        public override long GetTimestamp()
        {
            lock (_sync)
            {
                return _elapsedTicks;
            }
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(
            TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            FakeTimer timer = new(this, callback, state);
            lock (_sync)
            {
                timer.Change(dueTime, period);
                _timers.Add(timer);
                _timerCount++;
                NotifyWaitersLocked();
            }

            return timer;
        }

        public void Advance(TimeSpan amount)
        {
            List<FakeTimer> due = [];
            long now;
            lock (_sync)
            {
                _now = _now + amount;
                _elapsedTicks += amount.Ticks;
                now = _elapsedTicks;
                foreach (FakeTimer timer in _timers)
                {
                    if (timer.IsDue(now))
                    {
                        due.Add(timer);
                    }
                }
            }

            foreach (FakeTimer timer in due)
            {
                timer.Fire(now);
            }
        }

        public Task WaitForTimerCount(int count)
        {
            lock (_sync)
            {
                if (_timerCount >= count)
                {
                    return Task.CompletedTask;
                }

                TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, gate));
                return gate.Task;
            }
        }

        private void NotifyWaitersLocked()
        {
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (_timerCount >= _waiters[i].Count)
                {
                    _waiters[i].Gate.TrySetResult();
                    _waiters.RemoveAt(i);
                }
            }
        }

        private sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _time;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private readonly object _sync = new();
            private long _due = long.MaxValue;
            private TimeSpan _period = Timeout.InfiniteTimeSpan;
            private bool _disposed;

            public FakeTimer(FakeTimeProvider time, TimerCallback callback, object? state)
            {
                _time = time;
                _callback = callback;
                _state = state;
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (dueTime < TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan ||
                    period < TimeSpan.Zero && period != Timeout.InfiniteTimeSpan)
                {
                    throw new ArgumentOutOfRangeException();
                }

                long now = _time.GetTimestamp();
                bool fireNow;
                lock (_sync)
                {
                    if (_disposed)
                    {
                        return false;
                    }

                    _due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : now + dueTime.Ticks;
                    _period = period;
                    fireNow = _due <= now;
                }

                if (fireNow)
                {
                    ThreadPool.QueueUserWorkItem(_ => Fire(now));
                }

                return true;
            }

            public bool IsDue(long now)
            {
                lock (_sync)
                {
                    return !_disposed && _due <= now;
                }
            }

            public void Fire(long now)
            {
                lock (_sync)
                {
                    if (_disposed || _due > now)
                    {
                        return;
                    }

                    if (_period == Timeout.InfiniteTimeSpan)
                    {
                        _disposed = true;
                    }
                    else
                    {
                        _due = now + _period.Ticks;
                    }
                }

                _callback(_state);
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    _disposed = true;
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>
    /// Collects the raised <see cref="TranslatedSegment"/>s and lets a test
    /// wait until a given number of them has arrived, without sleeping.
    /// </summary>
    private sealed class ResultCollector
    {
        private readonly object _sync = new();
        private readonly List<TranslatedSegment> _results = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public IReadOnlyList<TranslatedSegment> Results
        {
            get
            {
                lock (_sync)
                {
                    return _results.ToArray();
                }
            }
        }

        public void Add(TranslatedSegment result)
        {
            lock (_sync)
            {
                _results.Add(result);
                for (int i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (_results.Count >= _waiters[i].Count)
                    {
                        _waiters[i].Gate.TrySetResult();
                        _waiters.RemoveAt(i);
                    }
                }
            }
        }

        /// <summary>Completes when at least <paramref name="count"/> results have arrived.</summary>
        public Task WaitForCount(int count)
        {
            lock (_sync)
            {
                if (_results.Count >= count)
                {
                    return Task.CompletedTask;
                }

                TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, gate));
                return gate.Task;
            }
        }
    }
}