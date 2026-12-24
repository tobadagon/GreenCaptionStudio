using System.ComponentModel;
using System.Windows.Input;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for the "What this app needs" view models.</summary>
public class RequirementsViewModelTests
{
    [Fact]
    public async Task RefreshAsync_EverythingPresent_FillsFourReadyRows()
    {
        var vm = NewViewModel(new FakeDiscovery(() => Report(true, true, "EN-us", "es-mx")));

        await vm.RefreshAsync();

        Assert.Equal(
            ["Windows Live Captions", "English speech", "Spanish speech", "Sandboxie-Plus"],
            vm.Items.Select(row => row.Name));
        Assert.All(vm.Items, row => Assert.True(row.IsReady));
        Assert.Equal(["Installed.", "Installed.", "Installed."], vm.Items.Take(3).Select(row => row.Detail));
        Assert.Equal("Sandboxie detail", vm.Items[3].Detail);
        Assert.All(vm.Items.Take(3), row =>
        {
            Assert.Null(row.ActionText);
            Assert.Null(row.ActionCommand);
        });
        Assert.Equal("Check for updates", vm.Items[3].ActionText);
        Assert.Equal("Website", vm.Items[3].WebsiteText);
    }

    [Fact]
    public async Task RefreshAsync_EverythingMissing_FillsActionsAndDetails()
    {
        var vm = NewViewModel(new FakeDiscovery(() => Report(false, false)));

        await vm.RefreshAsync();

        Assert.All(vm.Items, row => Assert.False(row.IsReady));
        Assert.Equal(
            ["Open Windows Update", "Open language settings", "Open language settings", "Install"],
            vm.Items.Select(row => row.ActionText));
        Assert.Equal("Needs Windows 11, version 22H2 or later.", vm.Items[0].Detail);
        Assert.Equal(
            "In Windows, add English (United States), open its language options and download Enhanced speech recognition.",
            vm.Items[1].Detail);
        Assert.Equal(
            "In Windows, add Spanish (Mexico), open its language options and download Enhanced speech recognition.",
            vm.Items[2].Detail);
        Assert.Equal("Sandboxie detail", vm.Items[3].Detail);
        Assert.Equal("Website", vm.Items[3].WebsiteText);
    }

    [Fact]
    public async Task Buttons_OpenTheExpectedAddresses()
    {
        var runner = new FakeRunner();
        var vm = NewViewModel(new FakeDiscovery(() => Report(false, false)), runner: runner);
        await vm.RefreshAsync();

        await ExecuteAsync(vm, vm.Items[0].ActionCommand!);
        await ExecuteAsync(vm, vm.Items[1].ActionCommand!);
        await ExecuteAsync(vm, vm.Items[2].ActionCommand!);
        await ExecuteAsync(vm, vm.Items[3].WebsiteCommand!);

        Assert.Equal(
            [
                "ms-settings:windowsupdate",
                "ms-settings:regionlanguage",
                "ms-settings:regionlanguage",
                "https://github.com/sandboxie-plus/Sandboxie/releases/latest",
            ],
            runner.Opened);
    }

    [Fact]
    public async Task Install_UsesSandboxieId_RefreshesAndKeepsResultMessage()
    {
        var discovery = new FakeDiscovery(() => Report(false, false));
        var installer = new FakeInstaller();
        var vm = NewViewModel(discovery, installer);
        await vm.RefreshAsync();
        discovery.SetReport(() => Report(true, true, "en-US", "es-MX"));

        await ExecuteAsync(vm, vm.Items[3].ActionCommand!);

        Assert.Equal(1, installer.InstallCalls);
        Assert.Equal("Sandboxie.Plus", installer.LastId);
        Assert.Equal(2, discovery.CallCount);
        Assert.Equal("Sandboxie-Plus is ready.", vm.Message);
        Assert.Equal("Check for updates", vm.Items[3].ActionText);
    }

    [Fact]
    public async Task CheckThenUpdate_ChangesTheButtonAndRunsUpdate()
    {
        var discovery = new FakeDiscovery(() => Report(true, true, "en-US", "es-MX"));
        var installer = new FakeInstaller { CheckOutcome = InstallResult.UpdateAvailable };
        var vm = NewViewModel(discovery, installer);
        await vm.RefreshAsync();

        await ExecuteAsync(vm, vm.Items[3].ActionCommand!);

        Assert.Equal(1, installer.CheckCalls);
        Assert.Equal("Update", vm.Items[3].ActionText);
        Assert.Equal("A newer version is available.", vm.Message);

        await ExecuteAsync(vm, vm.Items[3].ActionCommand!);

        Assert.Equal(1, installer.UpdateCalls);
        Assert.Equal("Sandboxie.Plus", installer.LastId);
        Assert.Equal(2, discovery.CallCount);
        Assert.Equal("Sandboxie-Plus is ready.", vm.Message);
    }

    [Fact]
    public async Task RunningSession_RefusesInstallAndUpdateWithoutRunningThem()
    {
        var installer = new FakeInstaller();
        var installing = NewViewModel(
            new FakeDiscovery(() => Report(false, false)), installer, isSessionRunning: () => true);
        await installing.RefreshAsync();

        await ExecuteAsync(installing, installing.Items[3].ActionCommand!);

        Assert.Equal(0, installer.InstallCalls);
        Assert.Equal("Press Stop first, then try again.", installing.Message);

        bool running = false;
        var updating = NewViewModel(
            new FakeDiscovery(() => Report(true, true, "en-US", "es-MX")), installer,
            isSessionRunning: () => running);
        installer.CheckOutcome = InstallResult.UpdateAvailable;
        await updating.RefreshAsync();
        await ExecuteAsync(updating, updating.Items[3].ActionCommand!);
        running = true;

        await ExecuteAsync(updating, updating.Items[3].ActionCommand!);

        Assert.Equal(0, installer.UpdateCalls);
        Assert.Equal("Press Stop first, then try again.", updating.Message);
    }

    [Theory]
    [InlineData(InstallResult.Done, "Sandboxie-Plus is ready.")]
    [InlineData(InstallResult.AlreadyCurrent, "You have the newest version.")]
    [InlineData(InstallResult.UpdateAvailable, "A newer version is available.")]
    [InlineData(InstallResult.Cancelled, "The installation was cancelled.")]
    [InlineData(InstallResult.RestartNeeded, "Restart the computer to finish.")]
    [InlineData(InstallResult.InUse, "Close Sandboxie-Plus and try again.")]
    [InlineData(InstallResult.NoInternet, "There is no internet connection.")]
    [InlineData(InstallResult.Blocked, "This computer does not allow the installation.")]
    [InlineData(InstallResult.InstallerMissing, "Windows cannot install it by itself here. Use the Website button.")]
    [InlineData(InstallResult.Failed, "It did not work. Try again, or use the Website button.")]
    public async Task InstallResult_ShowsTheSpecifiedMessage(InstallResult result, string expected)
    {
        var installer = new FakeInstaller { InstallOutcome = result };
        var vm = NewViewModel(new FakeDiscovery(() => Report(false, false)), installer);
        await vm.RefreshAsync();

        await ExecuteAsync(vm, vm.Items[3].ActionCommand!);

        Assert.Equal(expected, vm.Message);
    }

    [Fact]
    public async Task Refresh_BusyDisablesEveryVisibleButton()
    {
        var discovery = new FakeDiscovery(() => Report(false, false));
        var vm = NewViewModel(discovery);
        await vm.RefreshAsync();
        var started = NewSignal();
        var gate = NewSignal();
        discovery.Started = started;
        discovery.Gate = gate;

        Task refresh = vm.RefreshAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        AssertButtonsDisabled(vm);
        gate.SetResult(true);
        await refresh;
        Assert.False(vm.IsBusy);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task InstallerAction_BusyDisablesEveryVisibleButton()
    {
        var installer = new FakeInstaller();
        var vm = NewViewModel(
            new FakeDiscovery(() => Report(true, true, "en-US", "es-MX")), installer);
        await vm.RefreshAsync();
        var started = NewSignal();
        var gate = NewSignal();
        installer.Started = started;
        installer.Gate = gate;

        Task action = ExecuteAsync(vm, vm.Items[3].ActionCommand!);
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        AssertButtonsDisabled(vm);
        gate.SetResult(true);
        await action;
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task FailingDiscovery_DoesNotThrowAndShowsMessage()
    {
        var vm = NewViewModel(new FakeDiscovery(() => throw new InvalidOperationException("boom")));

        await vm.RefreshAsync();

        Assert.Equal("This computer could not be checked.", vm.Message);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task FailingOpen_DoesNotThrowAndShowsMessage()
    {
        var runner = new FakeRunner { ThrowOnOpen = true };
        var vm = NewViewModel(new FakeDiscovery(() => Report(false, false)), runner: runner);
        await vm.RefreshAsync();

        await ExecuteAsync(vm, vm.Items[0].ActionCommand!);

        Assert.Equal("The page could not be opened.", vm.Message);
    }

    [Fact]
    public void Rows_StartWithCheckingDetails()
    {
        var vm = NewViewModel();

        Assert.All(vm.Items, row => Assert.Equal("Checking…", row.Detail));
    }

    [Fact]
    public async Task RefreshAsync_ClearsAnOldMessage()
    {
        var discovery = new FakeDiscovery(() => throw new InvalidOperationException("boom"));
        var vm = NewViewModel(discovery);
        await vm.RefreshAsync();
        Assert.Equal("This computer could not be checked.", vm.Message);

        discovery.SetReport(() => Report(true, true));
        await vm.RefreshAsync();

        Assert.Equal(string.Empty, vm.Message);
    }

    private static RequirementsViewModel NewViewModel(
        FakeDiscovery? discovery = null,
        FakeInstaller? installer = null,
        FakeRunner? runner = null,
        Func<bool>? isSessionRunning = null) =>
        new(
            discovery ?? new FakeDiscovery(() => Report(true, true, "en-US", "es-MX")),
            installer ?? new FakeInstaller(),
            runner ?? new FakeRunner(),
            isSessionRunning ?? (() => false));

    private static EnvironmentReport Report(bool live, bool sandboxie, params string[] languages) =>
        new(
            new ComponentInfo(live, live ? "live" : null, live ? "1" : null, "Live detail"),
            new ComponentInfo(sandboxie, sandboxie ? "sandboxie" : null, sandboxie ? "1" : null, "Sandboxie detail"),
            new SandboxList(true, [], string.Empty))
        {
            SpeechLanguages = languages,
        };

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task ExecuteAsync(RequirementsViewModel vm, ICommand command)
    {
        var completed = NewSignal();
        PropertyChangedEventHandler handler = (_, args) =>
        {
            if (args.PropertyName == nameof(RequirementsViewModel.IsBusy) && !vm.IsBusy)
            {
                completed.TrySetResult(true);
            }
        };
        vm.PropertyChanged += handler;
        try
        {
            command.Execute(null);
            if (!vm.IsBusy)
            {
                return;
            }

            await completed.Task;
        }
        finally
        {
            vm.PropertyChanged -= handler;
        }
    }

    private static void AssertButtonsDisabled(RequirementsViewModel vm)
    {
        foreach (RequirementViewModel row in vm.Items)
        {
            if (row.ActionCommand is not null)
            {
                Assert.False(row.ActionCommand.CanExecute(null));
            }

            if (row.WebsiteCommand is not null)
            {
                Assert.False(row.WebsiteCommand.CanExecute(null));
            }
        }
    }

    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        private Func<EnvironmentReport> _factory;
        private int _calls;

        public FakeDiscovery(Func<EnvironmentReport> factory) => _factory = factory;

        public int CallCount => Volatile.Read(ref _calls);
        public TaskCompletionSource<bool>? Started { get; set; }
        public TaskCompletionSource<bool>? Gate { get; set; }

        public void SetReport(Func<EnvironmentReport> factory) => _factory = factory;

        public EnvironmentReport Discover()
        {
            Interlocked.Increment(ref _calls);
            Started?.TrySetResult(true);
            Gate?.Task.GetAwaiter().GetResult();
            return _factory();
        }
    }

    private sealed class FakeInstaller : IProgramInstaller
    {
        public InstallResult InstallOutcome { get; set; } = InstallResult.Done;
        public InstallResult UpdateOutcome { get; set; } = InstallResult.Done;
        public InstallResult CheckOutcome { get; set; } = InstallResult.AlreadyCurrent;
        public int InstallCalls { get; private set; }
        public int UpdateCalls { get; private set; }
        public int CheckCalls { get; private set; }
        public string? LastId { get; private set; }
        public TaskCompletionSource<bool>? Started { get; set; }
        public TaskCompletionSource<bool>? Gate { get; set; }

        public Task<InstallResult> InstallAsync(string id, CancellationToken cancellationToken)
        {
            InstallCalls++;
            LastId = id;
            return Run(InstallOutcome);
        }

        public Task<InstallResult> UpdateAsync(string id, CancellationToken cancellationToken)
        {
            UpdateCalls++;
            LastId = id;
            return Run(UpdateOutcome);
        }

        public Task<InstallResult> CheckForUpdateAsync(string id, CancellationToken cancellationToken)
        {
            CheckCalls++;
            LastId = id;
            return Run(CheckOutcome);
        }

        private async Task<InstallResult> Run(InstallResult result)
        {
            Started?.TrySetResult(true);
            if (Gate is not null)
            {
                await Gate.Task;
            }

            return result;
        }
    }

    private sealed class FakeRunner : IProgramRunner
    {
        public List<string> Opened { get; } = [];
        public bool ThrowOnOpen { get; set; }

        public void Open(string address)
        {
            if (ThrowOnOpen)
            {
                throw new InvalidOperationException("boom");
            }

            Opened.Add(address);
        }

        public Task<int> RunAsync(
            string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No real program may be started by these tests.");
    }
}
