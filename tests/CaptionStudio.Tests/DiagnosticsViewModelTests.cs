using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="DiagnosticsViewModel"/>'s environment and service rows.
/// Every test drives the view model with a private fake discovery; none of them
/// creates a production reader, a <see cref="System.Windows.Window"/> or an
/// <see cref="System.Windows.Application"/>, and none touches the real system.
/// </summary>
public class DiagnosticsViewModelTests
{
    private static DiagnosticsViewModel NewViewModel(
        IEnvironmentDiscovery discovery,
        Func<ICaptionSession>? createSession = null)
    {
        var conversation = new ConversationViewModel(new FakeClipboard());
        var session = new SessionViewModel(
            conversation,
            createSession,
            createSession is null ? "Captions are unavailable." : string.Empty,
            action => action());
        return new(session, discovery);
    }

    // ---- the constructor never starts a check ----

    [Fact]
    public void Constructor_DoesNotDiscover_RowsStartChecking()
    {
        var discovery = new FakeDiscovery(() => AllFound());

        var vm = NewViewModel(discovery);

        Assert.Equal(0, discovery.CallCount);
        Assert.False(vm.IsRefreshing);
        Assert.Equal(
            [EnvironmentCheckState.Checking, EnvironmentCheckState.Checking, EnvironmentCheckState.Checking],
            vm.EnvironmentItems.Select(item => item.State));
        Assert.Equal(
            ["Windows Live Captions", "Sandboxie-Plus", "Sandboxes"],
            vm.EnvironmentItems.Select(item => item.Name));
    }

    // ---- the shared service row ----

    [Fact]
    public void ServiceStatus_OneRowShowsTheUnavailableSession()
    {
        var vm = NewViewModel(new FakeDiscovery(AllFound));

        var row = Assert.Single(vm.ServiceStatusItems);
        Assert.Equal("Live captions and translation", row.ServiceName);
        Assert.Equal(ServiceState.Disconnected, row.State);
        Assert.Equal("Stopped", row.StatusText);
        Assert.Equal("Captions are unavailable.", row.Detail);
    }

    [Fact]
    public async Task ServiceStatus_FollowsSessionStatusAndMessage()
    {
        var session = new FakeCaptionSession();
        var conversation = new ConversationViewModel(new FakeClipboard());
        var sessionViewModel = new SessionViewModel(
            conversation, () => session, string.Empty, action => action());
        var vm = new DiagnosticsViewModel(sessionViewModel, new FakeDiscovery(AllFound));
        var row = Assert.Single(vm.ServiceStatusItems);

        await sessionViewModel.StartAsync();

        Assert.Equal(ServiceState.Running, row.State);
        Assert.Equal("Running", row.StatusText);
        Assert.Equal(string.Empty, row.Detail);

        session.Fail(new InvalidOperationException("worker broke"));

        Assert.Equal(ServiceState.Error, row.State);
        Assert.Equal("Error", row.StatusText);
        Assert.Equal("Captions stopped because of an error: worker broke", row.Detail);
    }

    // ---- everything found ----

    [Fact]
    public async Task RefreshAsync_EverythingFound_RowsShowFound()
    {
        var discovery = new FakeDiscovery(() => AllFound());
        var vm = NewViewModel(discovery);

        await vm.RefreshAsync();

        Assert.Equal(1, discovery.CallCount);
        Assert.False(vm.IsRefreshing);
        Assert.Equal(
            [EnvironmentCheckState.Found, EnvironmentCheckState.Found, EnvironmentCheckState.Found],
            vm.EnvironmentItems.Select(item => item.State));
        Assert.Equal(@"X:\Win\System32\LiveCaptions.exe", vm.EnvironmentItems[0].Path);
        Assert.Equal("Work, Play", vm.EnvironmentItems[2].Detail);
    }

    // ---- nothing installed ----

    [Fact]
    public async Task RefreshAsync_NothingInstalled_RowsShowNotFoundAndUnknown()
    {
        var discovery = new FakeDiscovery(NothingFound);
        var vm = NewViewModel(discovery);

        await vm.RefreshAsync();

        Assert.Equal(
            [EnvironmentCheckState.NotFound, EnvironmentCheckState.NotFound, EnvironmentCheckState.Unknown],
            vm.EnvironmentItems.Select(item => item.State));
        Assert.Null(vm.EnvironmentItems[0].Path);
        Assert.Null(vm.EnvironmentItems[1].Path);
    }

    // ---- sandboxes unreadable ----

    [Fact]
    public async Task RefreshAsync_UnreadableSandboxes_SandboxesRowUnknown()
    {
        var discovery = new FakeDiscovery(AllFoundWithUnreadableSandboxes);
        var vm = NewViewModel(discovery);

        await vm.RefreshAsync();

        Assert.Equal(EnvironmentCheckState.Found, vm.EnvironmentItems[0].State);
        Assert.Equal(EnvironmentCheckState.Found, vm.EnvironmentItems[1].State);
        Assert.Equal(EnvironmentCheckState.Unknown, vm.EnvironmentItems[2].State);
        Assert.Contains("Sandboxie.ini", vm.EnvironmentItems[2].Detail);
    }

    // ---- a discovery that throws ----

    [Fact]
    public async Task RefreshAsync_DiscoveryThrows_AllRowsUnknownAndNothingEscapes()
    {
        var discovery = new FakeDiscovery(() => throw new InvalidOperationException("boom"));
        var vm = NewViewModel(discovery);

        await vm.RefreshAsync(); // must not throw

        Assert.Equal(
            [EnvironmentCheckState.Unknown, EnvironmentCheckState.Unknown, EnvironmentCheckState.Unknown],
            vm.EnvironmentItems.Select(item => item.State));
        Assert.All(vm.EnvironmentItems, item => Assert.False(string.IsNullOrWhiteSpace(item.Detail)));
        Assert.False(vm.IsRefreshing);
    }

    // ---- two concurrent refreshes run one check ----

    [Fact]
    public async Task RefreshAsync_SecondCallWhileFirstRunning_DiscoversOnlyOnce()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<EnvironmentReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new FakeDiscovery(AllFound, started, gate);
        var vm = NewViewModel(discovery);

        Task first = vm.RefreshAsync();      // starts and blocks inside Discover
        await started.Task;                  // wait until Discover has really begun

        Task second = vm.RefreshAsync();     // arrives while the first is running

        Assert.Equal(1, discovery.CallCount);
        Assert.True(vm.IsRefreshing);
        Assert.False(vm.RefreshCommand.CanExecute(null));

        gate.SetResult(AllFound());          // let the first check finish
        await first;
        await second;

        Assert.Equal(1, discovery.CallCount);
        Assert.False(vm.IsRefreshing);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    // ---- rows change after a refresh ----

    [Fact]
    public async Task RefreshAsync_RunTwice_RowsChangeAndNotify()
    {
        var discovery = new FakeDiscovery(NothingFound);
        var vm = NewViewModel(discovery);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        await vm.RefreshAsync();
        Assert.Contains(nameof(vm.EnvironmentItems), changed);
        Assert.Equal(EnvironmentCheckState.NotFound, vm.EnvironmentItems[0].State);

        discovery.SetReport(AllFound);
        changed.Clear();
        await vm.RefreshAsync();

        Assert.Contains(nameof(vm.EnvironmentItems), changed);
        Assert.Equal(
            [EnvironmentCheckState.Found, EnvironmentCheckState.Found, EnvironmentCheckState.Found],
            vm.EnvironmentItems.Select(item => item.State));
        Assert.Equal(2, discovery.CallCount);
    }

    // ---- reports ----

    private static EnvironmentReport AllFound() =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "10.2501.15.0", "Live Captions 10.2501.15.0 was found."),
            new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.15.12", "Sandboxie-Plus 1.15.12 was found."),
            new SandboxList(true, ["Work", "Play"], "2 sandboxes were found."));

    private static EnvironmentReport AllFoundWithUnreadableSandboxes() =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "10.2501.15.0", "Live Captions 10.2501.15.0 was found."),
            new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.15.12", "Sandboxie-Plus 1.15.12 was found."),
            new SandboxList(false, [], "Sandboxie.ini could not be read."));

    private static EnvironmentReport NothingFound() =>
        new(
            new ComponentInfo(false, null, null, "Live Captions was not found."),
            new ComponentInfo(false, null, null, "Sandboxie-Plus was not found."),
            new SandboxList(false, [], "Sandboxie.ini could not be read."));

    /// <summary>
    /// A fake <see cref="IEnvironmentDiscovery"/> that counts calls, returns a
    /// swappable report and can block inside <see cref="Discover"/> on a gate so
    /// a second refresh can arrive while the first is still running.
    /// </summary>
    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        private readonly TaskCompletionSource<bool>? _started;
        private readonly TaskCompletionSource<EnvironmentReport>? _gate;
        private Func<EnvironmentReport> _factory;
        private int _calls;

        public FakeDiscovery(
            Func<EnvironmentReport> factory,
            TaskCompletionSource<bool>? started = null,
            TaskCompletionSource<EnvironmentReport>? gate = null)
        {
            _factory = factory;
            _started = started;
            _gate = gate;
        }

        public int CallCount => Volatile.Read(ref _calls);

        public void SetReport(Func<EnvironmentReport> factory) => _factory = factory;

        public EnvironmentReport Discover()
        {
            Interlocked.Increment(ref _calls);
            _started?.TrySetResult(true);
            if (_gate is not null)
            {
                _gate.Task.GetAwaiter().GetResult();
            }

            return _factory();
        }
    }
}
