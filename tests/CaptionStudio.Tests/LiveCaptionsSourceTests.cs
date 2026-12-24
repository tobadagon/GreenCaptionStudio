using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="LiveCaptionsSource"/>: the poll interval
/// validation, start/stop/dispose semantics and the loop surviving failing
/// polls and failing <see cref="ICaptionSource.SnapshotObserved"/>
/// subscribers. Every test waits on a <see cref="TaskCompletionSource{TResult}"/>
/// with a 5 second timeout instead of sleeping; none of them creates
/// <see cref="UiaWindowSource"/> or touches real UI Automation.
/// </summary>
public class LiveCaptionsSourceTests
{
    private const string WorkerId = "worker-1";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    private static LiveCaptionsSource NewSource(IUiaWindowSource windows, TimeSpan? interval = null) =>
        new(new CaptionPoller(WorkerId, windows, new FakeTimeProvider()), WorkerId, interval ?? PollInterval);

    private static TaskCompletionSource<T> Tcs<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // ---- the constructor ----

    [Fact]
    public void Constructor_ZeroInterval_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => NewSource(new FakeWindowSource(), TimeSpan.Zero));
    }

    [Fact]
    public void Constructor_NegativeInterval_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => NewSource(new FakeWindowSource(), TimeSpan.FromSeconds(-1)));
    }

    // ---- starting ----

    [Fact]
    public async Task StartAsync_PollsImmediately_AndRaisesTheFirstSnapshot()
    {
        var window = new FakeWindow(new CaptionReadResult(CaptionReadStatus.Text, "hello"));
        var source = NewSource(new FakeWindowSource { WindowToReturn = window });
        var snapshot = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) => snapshot.TrySetResult(s);

        await source.StartAsync();
        try
        {
            CaptionSnapshot first = await snapshot.Task.WaitAsync(WaitTimeout);

            Assert.Equal(WorkerId, first.WorkerId);
            Assert.Equal("hello", first.Text);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task StartAsync_Twice_ThrowsInvalidOperationException()
    {
        var source = NewSource(new FakeWindowSource());

        await source.StartAsync();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => source.StartAsync());
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    // ---- stopping ----

    [Fact]
    public async Task StopAsync_WhenNeverStarted_DoesNothing()
    {
        var source = NewSource(new FakeWindowSource());

        await source.StopAsync(); // must not throw
    }

    [Fact]
    public async Task DisposeAsync_WhenNeverStarted_DoesNothing()
    {
        var source = NewSource(new FakeWindowSource());

        await source.DisposeAsync(); // must not throw
    }

    [Fact]
    public async Task StopAsync_StopsTheLoop_AndStartingAgainIsAllowed()
    {
        var window = new FakeWindow(new CaptionReadResult(CaptionReadStatus.Text, "one"));
        var source = NewSource(new FakeWindowSource { WindowToReturn = window });
        var observed = new List<CaptionSnapshot>();
        var first = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) =>
        {
            lock (observed)
            {
                observed.Add(s);
            }

            first.TrySetResult(s);
        };

        await source.StartAsync();
        await first.Task.WaitAsync(WaitTimeout);

        await source.StopAsync(); // StopAsync waits for the loop to end

        // The changed text must not be observed while the source is stopped,
        // and starting again must be allowed and pick the change up.
        window.Result = new CaptionReadResult(CaptionReadStatus.Text, "two");
        var second = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) => second.TrySetResult(s);

        await source.StartAsync();
        try
        {
            CaptionSnapshot restarted = await second.Task.WaitAsync(WaitTimeout);
            Assert.Equal("two", restarted.Text);

            lock (observed)
            {
                Assert.Equal(2, observed.Count);
            }
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task DisposeAsync_StopsTheLoop()
    {
        var source = NewSource(new FakeWindowSource());

        await source.StartAsync();
        await source.DisposeAsync(); // stops the loop; must not throw

        // A disposed source can be started again.
        await source.StartAsync();
        await source.StopAsync();
    }

    // ---- errors never end the loop ----

    [Fact]
    public async Task PollException_DoesNotEndTheLoop_IsRecorded_AndClearedByTheGoodPoll()
    {
        var windows = new FlakyWindowSource();
        var source = NewSource(windows);
        var snapshot = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) => snapshot.TrySetResult(s);

        await source.StartAsync();
        try
        {
            // The first two searches fail. The second failure is signalled
            // from inside the search, so the loop is provably still alive
            // after the first failure and LastError holds its message.
            await windows.SecondCallHappened.WaitAsync(WaitTimeout);
            Assert.NotNull(source.LastError);

            windows.SucceedFromCall3 = true;
            await snapshot.Task.WaitAsync(WaitTimeout); // the loop survived
            Assert.Null(source.LastError);              // the good poll cleared it
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task SubscriberException_DoesNotEndTheLoop()
    {
        var window = new FakeWindow(new CaptionReadResult(CaptionReadStatus.Text, "one"));
        var source = NewSource(new FakeWindowSource { WindowToReturn = window });
        var first = Tcs<CaptionSnapshot>();
        var second = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) =>
        {
            if (first.Task.IsCompleted)
            {
                second.TrySetResult(s);
            }
            else
            {
                first.TrySetResult(s);
                throw new InvalidOperationException("subscriber boom");
            }
        };

        await source.StartAsync();
        try
        {
            await first.Task.WaitAsync(WaitTimeout);

            // The failing subscriber must not end the loop: a later change
            // must still be observed.
            window.Result = new CaptionReadResult(CaptionReadStatus.Text, "two");
            await second.Task.WaitAsync(WaitTimeout);

            Assert.Null(source.LastError);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    // ---- a read that throws ----

    [Fact]
    public async Task ReadException_DoesNotEndTheLoop_AndTheReplacementWindowsSnapshotIsRaised()
    {
        var windows = new RecoveringWindowSource();
        var source = NewSource(windows);
        var snapshot = Tcs<CaptionSnapshot>();
        source.SnapshotObserved += (_, s) => snapshot.TrySetResult(s);

        await source.StartAsync();
        try
        {
            // The first window's read throws. The second search being
            // attempted proves the loop survived the failing read.
            await windows.SecondSearchHappened.WaitAsync(WaitTimeout);

            CaptionSnapshot observed = await snapshot.Task.WaitAsync(WaitTimeout);
            Assert.Equal("hello", observed.Text);
            Assert.Null(source.LastError);
        }
        finally
        {
            await source.DisposeAsync();
        }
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
    /// Returns a window whose read throws on the first search (like a window
    /// that died under UI Automation) and a working window from the second
    /// search on. Signals <see cref="SecondSearchHappened"/> when the second
    /// search is attempted, which proves the loop survived the failing read.
    /// </summary>
    private sealed class RecoveringWindowSource : IUiaWindowSource
    {
        private readonly TaskCompletionSource _secondSearch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int SearchCount { get; private set; }

        public Task SecondSearchHappened => _secondSearch.Task;

        public ICaptionWindow? FindCaptionWindow(int? processId)
        {
            SearchCount++;
            if (SearchCount == 2)
            {
                _secondSearch.TrySetResult();
            }

            return SearchCount == 1
                ? new ThrowingWindow()
                : new FakeWindow(new CaptionReadResult(CaptionReadStatus.Text, "hello"));
        }
    }

    /// <summary>
    /// Fails the first two window searches and succeeds from the third on.
    /// Signals <see cref="SecondCallHappened"/> when the second search is
    /// attempted, which proves the loop survived the first failure.
    /// </summary>
    private sealed class FlakyWindowSource : IUiaWindowSource
    {
        private readonly TaskCompletionSource _secondCall = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public bool SucceedFromCall3 { get; set; }

        public Task SecondCallHappened => _secondCall.Task;

        public ICaptionWindow? FindCaptionWindow(int? processId)
        {
            CallCount++;
            if (CallCount == 2)
            {
                _secondCall.TrySetResult();
            }

            if (CallCount <= 2 || !SucceedFromCall3)
            {
                throw new InvalidOperationException($"search failed ({CallCount})");
            }

            return new FakeWindow(new CaptionReadResult(CaptionReadStatus.Text, "hello"));
        }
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