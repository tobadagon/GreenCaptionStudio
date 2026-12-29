using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="PreviewTranslator"/>. Provider answers and clock
/// timers are released explicitly; no test uses a fixed sleep.
/// </summary>
public class PreviewTranslatorTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan FailurePause = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Update_SendsLanguagesAndEmptyContext_ThenRaisesTranslation()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(42, "hello world");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

        FakeProvider.PendingRequest first = provider.Requests[0];
        Assert.Equal("hello world", first.Request.Text);
        Assert.Equal("English", first.Request.SourceLanguage);
        Assert.Equal("Spanish", first.Request.TargetLanguage);
        Assert.Empty(first.Request.Context);
        Assert.Empty(results.Results);

        first.Completion.TrySetResult(TranslationResult.Ok("hola mundo"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        PreviewTranslation preview = Assert.Single(results.Results);
        Assert.Equal(42, preview.Sentence);
        Assert.Equal("hello world", preview.Source);
        Assert.Equal("hola mundo", preview.Translation);
    }

    [Fact]
    public async Task Update_WhileRequestRuns_KeepsOnlyNewestUnsentText()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "second text");
        translator.Update(1, "third text");
        translator.Update(1, "third text");

        Assert.Single(provider.Requests);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);

        Assert.Equal("third text", provider.Requests[1].Request.Text);
        Assert.Equal("first text", results.Results[0].Source);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("third translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task SameSentenceAndTextAsLastUpdate_DoesNotRequestAgain()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "same text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        translator.Update(1, "same text");
        translator.Update(1, "different text");
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);

        Assert.Equal("different text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("new translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task TextWithFewerThanTwoWords_IsNotSent()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);

        translator.Update(1, "one");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        translator.Update(1, " \t ");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        translator.Update(1, "one two");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

        Assert.Equal("one two", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("uno dos"));
    }

    [Theory]
    [InlineData("你好吗")]
    [InlineData("こんにちは")]
    public async Task Update_NoSpaceScriptWithTwoWords_SendsPreview(string text)
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, text);
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

        Assert.Equal(text, provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task Update_OneChineseCharacter_IsNotSent()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);

        translator.Update(1, "你");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        translator.Update(1, "你好吗");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

        Assert.Equal("你好吗", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task AnswerWithNewerTextOfSameSentence_IsRaised_AndNextWaitsForInterval()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time, Interval);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "newest text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("old translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("newest text", provider.Requests[1].Request.Text);
        Assert.Equal("old translation", Assert.Single(results.Results).Translation);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("new translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task FirstRequestOfNewSentence_AlsoKeepsInterval()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time, Interval);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(2, "second text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("old translation"));
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

        // The old sentence's answer is not the newest sentence's answer.
        Assert.Empty(results.Results);
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("second text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        Assert.Equal(2, results.Results[0].Sentence);
    }

    [Fact]
    public async Task ClockMovedBackDuringMinimumInterval_DoesNotDelayNextRequest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time, Interval);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "newest text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

        time.MoveWallClock(TimeSpan.FromHours(-1));
        translator.Update(1, "after clock move");
        await time.WaitForTimerCount(2).WaitAsync(WaitTimeout);

        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("after clock move", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("new translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task ClockMovedForwardDuringMinimumInterval_DoesNotSkipNextRequest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time, Interval);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "newest text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

        time.MoveWallClock(TimeSpan.FromHours(1));
        translator.Update(1, "after clock move");
        await time.WaitForTimerCount(2).WaitAsync(WaitTimeout);
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("after clock move", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("new translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task AnswerForAnotherSentence_IsDropped()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(2, "second text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("old translation"));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);

        Assert.Empty(results.Results);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        Assert.Equal(2, results.Results[0].Sentence);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("empty")]
    [InlineData("throwing")]
    public async Task FailedEmptyOrThrowingRequest_RaisesNothing_Pauses_ThenSendsNewest(string kind)
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            TimeSpan.Zero,
            FailurePause);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "newest text");
        switch (kind)
        {
            case "failed":
                provider.Requests[0].Completion.TrySetResult(TranslationResult.Fail("no translation"));
                break;
            case "empty":
                provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok(string.Empty));
                break;
            default:
                provider.Requests[0].Completion.TrySetException(
                    new InvalidOperationException("provider secret"));
                break;
        }

        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);
        Assert.Empty(results.Results);
        time.Advance(FailurePause);
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("newest text", provider.Requests[1].Request.Text);
        Assert.Empty(results.Results);

        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("final translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("final translation", Assert.Single(results.Results).Translation);
    }

    [Fact]
    public async Task ClockMovedBackDuringFailurePause_DoesNotDelayNextRequest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            TimeSpan.Zero,
            FailurePause);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "newest text");
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Fail("no translation"));
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);

        time.MoveWallClock(TimeSpan.FromHours(-1));
        translator.Update(1, "after clock move");
        await time.WaitForTimerCount(2).WaitAsync(WaitTimeout);

        time.Advance(FailurePause - TimeSpan.FromSeconds(1));
        await Task.Yield();
        Assert.Single(provider.Requests);

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("after clock move", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("final translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
    }

    [Fact]
    public async Task Clear_CancelsRunningRequest_DropsItsAnswerAndWaitingText()
    {
        var provider = new FakeProvider { IgnoreCancellation = true };
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "waiting text");
        translator.Clear();
        Assert.True(provider.Requests[0].CancellationToken.IsCancellationRequested);

        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("stale translation"));
        translator.Update(2, "new text");
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);

        Assert.Empty(results.Results);
        Assert.Equal("new text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("new translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        Assert.Equal(2, results.Results[0].Sentence);
    }

    [Fact]
    public async Task DisposeAsync_WaitsForRunningRequest_AndUpdateAfterwardsDoesNothing()
    {
        var provider = new FakeProvider { IgnoreCancellation = true };
        var time = new FakeTimeProvider();
        var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Task disposing = translator.DisposeAsync().AsTask();
        Assert.False(disposing.IsCompleted);
        translator.Update(2, "after dispose");

        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("stale translation"));
        await disposing.WaitAsync(WaitTimeout);
        Assert.Empty(results.Results);
        Assert.Single(provider.Requests);

        translator.Update(3, "also ignored");
        Assert.Single(provider.Requests);
    }

    [Fact]
    public async Task ThrowingSubscriber_DoesNotBreakOtherSubscribersOrWorker()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var results = new ResultCollector();
        translator.Translated += (_, _) => throw new InvalidOperationException("subscriber broke");
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        translator.Update(1, "second text");
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
        await results.WaitForCount(2).WaitAsync(WaitTimeout);
        Assert.Equal(["first translation", "second translation"], results.Results.Select(r => r.Translation));
    }

    [Fact]
    public async Task Update_ThreeChangesWait_ForFourthToSendNewest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 4,
            idleDelay: TimeSpan.FromSeconds(30));

        translator.Update(1, "first text");
        translator.Update(1, "second text");
        translator.Update(1, "third text");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));

        translator.Update(1, "fourth text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);

        Assert.Equal("fourth text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task Update_IdlePause_SendsNewestOnce_AndDoesNotRepeatIt()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 4,
            idleDelay: TimeSpan.FromSeconds(2));
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);
        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("first text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(2).WaitAsync(TimeSpan.FromMilliseconds(100)));
    }

    [Fact]
    public async Task Update_ChangeRestartsIdleWait()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 4,
            idleDelay: TimeSpan.FromSeconds(2));

        translator.Update(1, "first text");
        await time.WaitForTimerCount(1).WaitAsync(WaitTimeout);
        time.Advance(TimeSpan.FromSeconds(1));
        translator.Update(1, "second text");
        await time.WaitForTimerCount(2).WaitAsync(WaitTimeout);

        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));

        time.Advance(TimeSpan.FromSeconds(1));
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("second text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task Update_RequestStarts_ResetsChangeCounter()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 2,
            idleDelay: TimeSpan.FromSeconds(30));
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        translator.Update(1, "second text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        translator.Update(1, "third text");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(2).WaitAsync(TimeSpan.FromMilliseconds(100)));
        translator.Update(1, "fourth text");
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("fourth text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
    }

    [Fact]
    public async Task Update_NewSentence_ResetsChangeCounter()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 2,
            idleDelay: TimeSpan.FromSeconds(30));
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        translator.Update(1, "second text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);

        translator.Update(2, "third text");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(2).WaitAsync(TimeSpan.FromMilliseconds(100)));
        translator.Update(2, "fourth text");
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("fourth text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
    }

    [Fact]
    public async Task Update_Clear_ResetsChangeCounterAndIdleWait()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 2,
            idleDelay: TimeSpan.FromSeconds(30));

        translator.Update(1, "first text");
        translator.Clear();
        translator.Update(1, "second text");
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));

        translator.Update(1, "third text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("third text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task Update_DuringRunningRequest_CountsTowardNextRequest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 2,
            idleDelay: TimeSpan.FromSeconds(30));
        var results = new ResultCollector();
        translator.Translated += (_, result) => results.Add(result);

        translator.Update(1, "first text");
        translator.Update(1, "second text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        translator.Update(1, "third text");
        translator.Update(1, "fourth text");
        Assert.Single(provider.Requests);

        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("first translation"));
        await results.WaitForCount(1).WaitAsync(WaitTimeout);
        await provider.WaitForRequestCount(2).WaitAsync(WaitTimeout);
        Assert.Equal("fourth text", provider.Requests[1].Request.Text);
        provider.Requests[1].Completion.TrySetResult(TranslationResult.Ok("second translation"));
    }

    [Fact]
    public async Task WaitFor_BlocksRequestsUntilReady_ThenSendsOnlyNewest()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(
            provider,
            time,
            changesPerRequest: 4,
            idleDelay: TimeSpan.FromSeconds(2));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        translator.WaitFor(ready.Task);

        translator.Update(1, "first text");
        translator.Update(1, "second text");
        translator.Update(1, "third text");
        translator.Update(1, "fourth text");
        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        ready.SetResult();
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("fourth text", Assert.Single(provider.Requests).Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task WaitFor_FaultedTaskAlsoReleasesRequests()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        translator.WaitFor(ready.Task);
        translator.Update(1, "hello world");

        ready.SetException(new InvalidOperationException("preload failed"));
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("hello world", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task WaitFor_CancelledTaskAlsoReleasesRequests()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        translator.WaitFor(ready.Task);
        translator.Update(1, "hello world");

        ready.SetCanceled();
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("hello world", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task WaitFor_OldTaskDoesNotReleaseANewerWait()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var oldReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        translator.WaitFor(oldReady.Task);
        translator.WaitFor(newReady.Task);
        translator.Update(1, "newest text");

        oldReady.SetResult();
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        newReady.SetResult();
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("newest text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task WaitFor_ClearWhileWaitingDropsTheText()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        await using var translator = NewTranslator(provider, time);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        translator.WaitFor(ready.Task);
        translator.Update(1, "dropped text");
        translator.Clear();

        ready.SetResult();
        await Assert.ThrowsAsync<TimeoutException>(
            () => provider.WaitForRequestCount(1).WaitAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Empty(provider.Requests);

        translator.Update(1, "new text");
        await provider.WaitForRequestCount(1).WaitAsync(WaitTimeout);
        Assert.Equal("new text", provider.Requests[0].Request.Text);
        provider.Requests[0].Completion.TrySetResult(TranslationResult.Ok("translation"));
    }

    [Fact]
    public async Task WaitFor_DisposeDoesNotWaitForReady_AndNullThrows()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var translator = NewTranslator(provider, time);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Throws<ArgumentNullException>(() => translator.WaitFor(null!));
        translator.WaitFor(ready.Task);
        translator.Update(1, "waiting text");

        await translator.DisposeAsync().AsTask().WaitAsync(WaitTimeout);
        translator.WaitFor(Task.CompletedTask);
        Assert.Empty(provider.Requests);
        ready.SetResult();
    }

    [Fact]
    public void Constructor_InvalidBatchingParameters_Throw()
    {
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        Assert.Throws<ArgumentOutOfRangeException>(
            () => NewTranslator(provider, time, changesPerRequest: 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => NewTranslator(provider, time, idleDelay: TimeSpan.FromTicks(-1)));
    }

    private static PreviewTranslator NewTranslator(
        ITranslationProvider provider,
        TimeProvider time,
        TimeSpan minInterval = default,
        TimeSpan failurePause = default,
        int changesPerRequest = 1,
        TimeSpan idleDelay = default) =>
        new(provider, "English", "Spanish", time, minInterval, failurePause, changesPerRequest, idleDelay);

    /// <summary>A provider whose answers the test releases explicitly.</summary>
    private sealed class FakeProvider : ITranslationProvider
    {
        private readonly object _sync = new();
        private readonly List<PendingRequest> _requests = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public bool IgnoreCancellation { get; init; }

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

        public async Task<TranslationResult> TranslateAsync(
            TranslationRequest request, CancellationToken cancellationToken = default)
        {
            PendingRequest pending = new(request, cancellationToken);
            lock (_sync)
            {
                _requests.Add(pending);
                NotifyWaitersLocked();
            }

            if (IgnoreCancellation)
            {
                return await pending.Completion.Task.ConfigureAwait(false);
            }

            return await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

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

        public sealed class PendingRequest
        {
            public PendingRequest(TranslationRequest request, CancellationToken cancellationToken)
            {
                Request = request;
                CancellationToken = cancellationToken;
            }

            public TranslationRequest Request { get; }
            public CancellationToken CancellationToken { get; }
            public TaskCompletionSource<TranslationResult> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>Collects events and signals waiters without sleeping.</summary>
    private sealed class ResultCollector
    {
        private readonly object _sync = new();
        private readonly List<PreviewTranslation> _results = [];
        private readonly List<(int Count, TaskCompletionSource Gate)> _waiters = [];

        public IReadOnlyList<PreviewTranslation> Results
        {
            get
            {
                lock (_sync)
                {
                    return _results.ToArray();
                }
            }
        }

        public void Add(PreviewTranslation result)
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

    /// <summary>
    /// A clock whose timers fire only when <see cref="Advance"/> is called.
    /// Wall-clock moves do not change elapsed time.
    /// </summary>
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
                // Initialize the due time before releasing waiters. Otherwise
                // Advance can run between registration and Change and miss it.
                timer.Change(dueTime, period);
                _timers.Add(timer);
                _timerCount++;
                NotifyWaitersLocked();
            }

            return timer;
        }

        public void MoveWallClock(TimeSpan amount)
        {
            lock (_sync)
            {
                _now = _now + amount;
            }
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
}
