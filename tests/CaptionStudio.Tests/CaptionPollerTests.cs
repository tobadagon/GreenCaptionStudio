using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="CaptionPoller"/>: which reads become snapshots, the
/// status after every poll, the timestamps from the <see cref="TimeProvider"/>
/// and the process id passed to the search. Every test uses private fakes;
/// none of them creates <see cref="UiaWindowSource"/> or touches real UI
/// Automation.
/// </summary>
public class CaptionPollerTests
{
    private const string WorkerId = "worker-1";
    private const int ProcessId = 4242;
    private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static CaptionPoller NewPoller(
        FakeWindowSource source,
        FakeTimeProvider time,
        int? processId = null) =>
        new(WorkerId, source, time, processId);

    private static FakeWindow WindowWith(string text) =>
        new(new CaptionReadResult(CaptionReadStatus.Text, text));

    // ---- status before the first poll ----

    [Fact]
    public void Status_BeforeFirstPoll_IsNoWindow()
    {
        var poller = NewPoller(new FakeWindowSource(), new FakeTimeProvider());

        Assert.Equal(CaptionPollerStatus.NoWindow, poller.Status);
    }

    // ---- finding the window ----

    [Fact]
    public void Poll_NoWindow_ReturnsNull_AndSearchesAgainOnTheNextPoll()
    {
        var source = new FakeWindowSource(); // never returns a window
        var poller = NewPoller(source, new FakeTimeProvider());

        Assert.Null(poller.Poll());
        Assert.Equal(CaptionPollerStatus.NoWindow, poller.Status);

        Assert.Null(poller.Poll()); // searched again, still nothing
        Assert.Equal([null, null], source.RequestedProcessIds);
    }

    [Fact]
    public void Poll_ProcessId_IsPassedToTheSearch()
    {
        var source = new FakeWindowSource { WindowToReturn = WindowWith("hello") };
        var poller = NewPoller(source, new FakeTimeProvider(), ProcessId);

        poller.Poll();

        Assert.Equal([ProcessId], source.RequestedProcessIds);
    }

    [Fact]
    public void Poll_NoProcessId_SearchesWithoutOne()
    {
        var source = new FakeWindowSource { WindowToReturn = WindowWith("hello") };
        var poller = NewPoller(source, new FakeTimeProvider());

        poller.Poll();

        Assert.Equal([(int?)null], source.RequestedProcessIds);
    }

    [Fact]
    public void Poll_WindowFound_IsReadWithoutAnotherSearch()
    {
        var source = new FakeWindowSource { WindowToReturn = WindowWith("hello") };
        var poller = NewPoller(source, new FakeTimeProvider());

        poller.Poll();
        poller.Poll();

        // One search, two reads: the window is kept between polls.
        Assert.Single(source.RequestedProcessIds);
        Assert.Equal(2, ((FakeWindow)source.WindowToReturn!).ReadCount);
    }

    // ---- snapshots and the clock ----

    [Fact]
    public void Poll_FirstText_ReturnsSnapshotStampedByTheTimeProvider()
    {
        var time = new FakeTimeProvider(); // sits at Epoch
        var window = WindowWith("hello");
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, time);

        CaptionSnapshot? snapshot = poller.Poll();

        Assert.NotNull(snapshot);
        Assert.Equal(WorkerId, snapshot.WorkerId);
        Assert.Equal("hello", snapshot.Text);
        Assert.Equal(Epoch, snapshot.ObservedAtUtc);
        Assert.Equal(CaptionPollerStatus.Reading, poller.Status);
    }

    [Fact]
    public void Poll_LaterSnapshot_UsesTheMovedClock()
    {
        var time = new FakeTimeProvider();
        var window = WindowWith("one");
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, time);

        CaptionSnapshot? first = poller.Poll();
        Assert.Equal(Epoch, first?.ObservedAtUtc);

        time.Advance(TimeSpan.FromSeconds(30));
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, "two");

        CaptionSnapshot? second = poller.Poll();
        Assert.Equal(Epoch.AddSeconds(30), second?.ObservedAtUtc);
    }

    [Fact]
    public void Poll_FirstEmptyText_ReturnsNoSnapshot()
    {
        var window = WindowWith(string.Empty);
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, new FakeTimeProvider());

        Assert.Null(poller.Poll());
        Assert.Equal(CaptionPollerStatus.Reading, poller.Status);
    }

    [Fact]
    public void Poll_SameTextAgain_ReturnsNoSnapshot()
    {
        var window = WindowWith("hello");
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, new FakeTimeProvider());

        Assert.NotNull(poller.Poll()); // "hello" is returned once
        Assert.Null(poller.Poll());    // the same text gives no new snapshot
    }

    [Fact]
    public void Poll_ChangedText_ReturnsNewSnapshot()
    {
        var window = WindowWith("hello");
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, new FakeTimeProvider());

        Assert.NotNull(poller.Poll());
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, "world");

        CaptionSnapshot? snapshot = poller.Poll();

        Assert.Equal("world", snapshot?.Text);
    }

    [Fact]
    public void Poll_TextBecomesEmpty_ReturnsEmptySnapshot()
    {
        var window = WindowWith("hello");
        var poller = NewPoller(new FakeWindowSource { WindowToReturn = window }, new FakeTimeProvider());

        Assert.NotNull(poller.Poll()); // "hello" was returned
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, string.Empty);

        CaptionSnapshot? snapshot = poller.Poll(); // text -> empty is a change

        Assert.NotNull(snapshot);
        Assert.Equal(string.Empty, snapshot.Text);
    }

    // ---- NoCaptionElement ----

    [Fact]
    public void Poll_NoCaptionElement_ReturnsNoSnapshot_AndKeepsTheWindow()
    {
        var window = new FakeWindow(new CaptionReadResult(CaptionReadStatus.NoCaptionElement, null));
        var source = new FakeWindowSource { WindowToReturn = window };
        var poller = NewPoller(source, new FakeTimeProvider());

        Assert.Null(poller.Poll());
        Assert.Equal(CaptionPollerStatus.NoCaptionElement, poller.Status);

        // The window is kept: the next poll reads it again without searching.
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, "hello");
        Assert.NotNull(poller.Poll());
        Assert.Single(source.RequestedProcessIds);
        Assert.Equal(2, window.ReadCount);
    }

    // ---- WindowGone ----

    [Fact]
    public void Poll_WindowGone_DropsTheWindow_AndSearchesAgainOnTheNextPoll()
    {
        var window = WindowWith("hello");
        var source = new FakeWindowSource { WindowToReturn = window };
        var poller = NewPoller(source, new FakeTimeProvider());

        Assert.NotNull(poller.Poll()); // holds the window, reads "hello"
        window.Result = new CaptionReadResult(CaptionReadStatus.WindowGone, null);

        Assert.Null(poller.Poll()); // the window is gone: no snapshot
        Assert.Equal(CaptionPollerStatus.NoWindow, poller.Status);

        var replacement = WindowWith("world");
        source.WindowToReturn = replacement;

        Assert.NotNull(poller.Poll()); // the next poll searched again
        Assert.Equal(2, source.RequestedProcessIds.Count);
        Assert.Equal(1, replacement.ReadCount);
        Assert.Equal(2, window.ReadCount); // the gone window was read twice in total
    }

    [Fact]
    public void Poll_SameTextAfterWindowComesBack_ReturnsNoSnapshot()
    {
        var window = WindowWith("hello");
        var source = new FakeWindowSource { WindowToReturn = window };
        var poller = NewPoller(source, new FakeTimeProvider());

        Assert.NotNull(poller.Poll()); // "hello" was returned
        window.Result = new CaptionReadResult(CaptionReadStatus.WindowGone, null);
        Assert.Null(poller.Poll());    // the window is gone

        // The window comes back showing the same text: nothing new.
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, "hello");
        Assert.Null(poller.Poll());
        Assert.Equal(2, source.RequestedProcessIds.Count); // searched again after the drop
    }

    // ---- a read that throws ----

    [Fact]
    public void Poll_ReadThrows_DropsTheBrokenWindow_AndSearchesAgainOnTheNextPoll()
    {
        var source = new FakeWindowSource { WindowToReturn = new ThrowingWindow() };
        var poller = NewPoller(source, new FakeTimeProvider());

        Assert.Throws<InvalidOperationException>(() => poller.Poll());
        Assert.Equal(CaptionPollerStatus.NoWindow, poller.Status);

        var replacement = WindowWith("hello");
        source.WindowToReturn = replacement;

        CaptionSnapshot? snapshot = poller.Poll();

        Assert.NotNull(snapshot);
        Assert.Equal("hello", snapshot.Text);
        Assert.Equal(2, source.RequestedProcessIds.Count); // searched again after the throw
        Assert.Equal(1, replacement.ReadCount);
    }

    /// <summary>
    /// Returns the canned window (or null) and records every process id the
    /// poller asked it to search for.
    /// </summary>
    private sealed class FakeWindowSource : IUiaWindowSource
    {
        public ICaptionWindow? WindowToReturn { get; set; }

        public List<int?> RequestedProcessIds { get; } = [];

        public ICaptionWindow? FindCaptionWindow(int? processId)
        {
            RequestedProcessIds.Add(processId);
            return WindowToReturn;
        }
    }

    /// <summary>
    /// Returns the canned result for every read and counts the reads.
    /// </summary>
    private sealed class FakeWindow(CaptionReadResult result) : ICaptionWindow
    {
        public CaptionReadResult Result { get; set; } = result;

        public int ReadCount { get; private set; }

        public CaptionReadResult ReadCaption()
        {
            ReadCount++;
            return Result;
        }
    }

    /// <summary>
    /// Throws on every read, like a window that died under UI Automation.
    /// </summary>
    private sealed class ThrowingWindow : ICaptionWindow
    {
        public CaptionReadResult ReadCaption() =>
            throw new InvalidOperationException("the window died");
    }

    /// <summary>
    /// A tiny <see cref="TimeProvider"/> whose clock only moves when a test
    /// moves it.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan amount) => _utcNow = _utcNow.Add(amount);
    }
}