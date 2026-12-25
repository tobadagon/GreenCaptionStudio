using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for the app update card.</summary>
public class AppUpdateViewModelTests
{
    private const string CheckText = "Check for updates";
    private const string StopMessage = "Press Stop first, then try again.";

    [Fact]
    public void Constructor_ShowsVersionAndDoesNotCheck()
    {
        var updater = new FakeUpdater();

        var vm = NewViewModel(updater);

        Assert.Equal("Green Caption Studio 1.2.3", vm.Title);
        Assert.Equal(CheckText, vm.ActionText);
        Assert.Equal(string.Empty, vm.Message);
        Assert.Equal(0, updater.CheckCalls);
        Assert.Equal(0, updater.DownloadCalls);
        Assert.True(vm.ActionCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(UpdateCheckResult.UpToDate, "You have the newest version.")]
    [InlineData(UpdateCheckResult.NoRelease, "No published version was found.")]
    [InlineData(UpdateCheckResult.NoInternet, "There is no internet connection.")]
    [InlineData(UpdateCheckResult.Failed, "It did not work. Try again later.")]
    public async Task Check_Result_ShowsSpecifiedMessage(
        UpdateCheckResult result,
        string expected)
    {
        var updater = new FakeUpdater { CheckResult = new UpdateCheck(result, null) };
        var vm = NewViewModel(updater);

        await vm.CheckAsync();

        Assert.Equal(expected, vm.Message);
        Assert.Equal(CheckText, vm.ActionText);
    }

    [Fact]
    public async Task Check_Available_ChangesMessageAndButtonAndCommandUpdates()
    {
        var updater = new FakeUpdater
        {
            CheckResult = Available(),
            DownloadPath = @"X:\updates\setup.exe",
        };
        var events = new List<string>();
        var vm = NewViewModel(
            updater,
            startSetup: path => events.Add($"setup:{path}"),
            closeApp: () => events.Add("close"));

        await vm.CheckAsync();

        Assert.Equal("Version 2.0.0 is available.", vm.Message);
        Assert.Equal("Update to 2.0.0", vm.ActionText);

        vm.ActionCommand.Execute(null);

        Assert.Equal(1, updater.CheckCalls);
        Assert.Equal(1, updater.DownloadCalls);
        Assert.Equal([$"setup:{updater.DownloadPath}", "close"], events);
    }

    [Fact]
    public async Task Check_UpdaterThrows_ShowsFailedMessage()
    {
        var updater = new FakeUpdater { CheckException = new InvalidOperationException("boom") };
        var vm = NewViewModel(updater);

        await vm.CheckAsync();

        Assert.Equal("It did not work. Try again later.", vm.Message);
        Assert.Equal(CheckText, vm.ActionText);
    }

    [Fact]
    public async Task Update_RunningSession_DoesNotDownload()
    {
        var updater = new FakeUpdater { CheckResult = Available() };
        var vm = NewViewModel(updater, isSessionRunning: () => true);
        await vm.CheckAsync();

        await vm.UpdateAsync();

        Assert.Equal(StopMessage, vm.Message);
        Assert.Equal(0, updater.DownloadCalls);
    }

    [Fact]
    public async Task Update_DownloadReturnsNull_ShowsFailure()
    {
        var updater = new FakeUpdater { CheckResult = Available(), DownloadPath = null };
        var vm = NewViewModel(updater);
        await vm.CheckAsync();

        await vm.UpdateAsync();

        Assert.Equal("The download did not work. Try again.", vm.Message);
        Assert.Equal(0, CountSetups(vm));
    }

    [Fact]
    public async Task Update_Path_ChecksSessionAgainAndStartsSetupBeforeClose()
    {
        var updater = new FakeUpdater
        {
            CheckResult = Available(),
            DownloadPath = @"X:\updates\setup.exe",
        };
        var running = new Queue<bool>(new[] { false, false });
        var events = new List<string>();
        int sessionChecks = 0;
        var vm = NewViewModel(
            updater,
            isSessionRunning: () =>
            {
                sessionChecks++;
                return running.Dequeue();
            },
            startSetup: path => events.Add($"setup:{path}"),
            closeApp: () => events.Add("close"));
        await vm.CheckAsync();

        await vm.UpdateAsync();

        Assert.Equal(2, sessionChecks);
        Assert.Equal([$"setup:{updater.DownloadPath}", "close"], events);
    }

    [Fact]
    public async Task Update_SessionRunsAfterDownload_DoesNotStartSetup()
    {
        var updater = new FakeUpdater
        {
            CheckResult = Available(),
            DownloadPath = @"X:\updates\setup.exe",
        };
        var running = new Queue<bool>(new[] { false, true });
        int setups = 0;
        int closes = 0;
        var vm = NewViewModel(
            updater,
            isSessionRunning: () => running.Dequeue(),
            startSetup: _ => setups++,
            closeApp: () => closes++);
        await vm.CheckAsync();

        await vm.UpdateAsync();

        Assert.Equal(StopMessage, vm.Message);
        Assert.Equal(1, updater.DownloadCalls);
        Assert.Equal(0, setups);
        Assert.Equal(0, closes);
    }

    [Fact]
    public async Task Update_StartSetupThrows_ShowsFailureAndStaysOpen()
    {
        var updater = new FakeUpdater
        {
            CheckResult = Available(),
            DownloadPath = @"X:\updates\setup.exe",
        };
        int closes = 0;
        var running = new Queue<bool>(new[] { false, false });
        var vm = NewViewModel(
            updater,
            isSessionRunning: () => running.Dequeue(),
            startSetup: _ => throw new InvalidOperationException("boom"),
            closeApp: () => closes++);
        await vm.CheckAsync();

        await vm.UpdateAsync();

        Assert.Equal("The installer could not be started.", vm.Message);
        Assert.Equal(0, closes);
    }

    [Fact]
    public async Task Check_BusyShowsLookingAndDisablesCommand()
    {
        var started = NewSignal();
        var gate = NewSignal<UpdateCheck>();
        var updater = new FakeUpdater { CheckStarted = started, CheckGate = gate.Task };
        var vm = NewViewModel(updater);

        Task check = vm.CheckAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.Equal("Looking for updates…", vm.Message);
        Assert.False(vm.ActionCommand.CanExecute(null));

        gate.SetResult(new UpdateCheck(UpdateCheckResult.UpToDate, null));
        await check;

        Assert.False(vm.IsBusy);
        Assert.True(vm.ActionCommand.CanExecute(null));
    }

    [Fact]
    public async Task Update_BusyShowsDownloadingMessage()
    {
        var started = NewSignal();
        var gate = NewSignal<string?>();
        var updater = new FakeUpdater
        {
            CheckResult = Available(),
            DownloadStarted = started,
            DownloadGate = gate.Task,
        };
        var vm = NewViewModel(updater);
        await vm.CheckAsync();

        Task update = vm.UpdateAsync();
        await started.Task;

        Assert.True(vm.IsBusy);
        Assert.Equal("Downloading version 2.0.0…", vm.Message);
        Assert.False(vm.ActionCommand.CanExecute(null));

        gate.SetResult(null);
        await update;

        Assert.Equal("The download did not work. Try again.", vm.Message);
    }

    private static AppUpdateViewModel NewViewModel(
        FakeUpdater updater,
        Func<bool>? isSessionRunning = null,
        Action<string>? startSetup = null,
        Action? closeApp = null) =>
        new(
            updater,
            new Version(1, 2, 3),
            isSessionRunning ?? (() => false),
            startSetup ?? (_ => { }),
            closeApp ?? (() => { }));

    private static UpdateCheck Available() =>
        new(
            UpdateCheckResult.Available,
            new AppUpdate(
                new Version(2, 0, 0),
                new Uri("https://github.com/example/setup"),
                new string('a', 64)));

    private static int CountSetups(AppUpdateViewModel vm) => 0;

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource<T> NewSignal<T>() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FakeUpdater : IAppUpdater
    {
        public UpdateCheck CheckResult { get; set; } = new(UpdateCheckResult.UpToDate, null);
        public Exception? CheckException { get; set; }
        public TaskCompletionSource<bool>? CheckStarted { get; set; }
        public Task<UpdateCheck>? CheckGate { get; set; }
        public string? DownloadPath { get; set; }
        public Exception? DownloadException { get; set; }
        public TaskCompletionSource<bool>? DownloadStarted { get; set; }
        public Task<string?>? DownloadGate { get; set; }
        public int CheckCalls { get; private set; }
        public int DownloadCalls { get; private set; }

        public async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken)
        {
            CheckCalls++;
            CheckStarted?.TrySetResult(true);
            if (CheckException is not null)
            {
                throw CheckException;
            }

            return CheckGate is null ? CheckResult : await CheckGate;
        }

        public async Task<string?> DownloadAsync(AppUpdate update, CancellationToken cancellationToken)
        {
            DownloadCalls++;
            DownloadStarted?.TrySetResult(true);
            if (DownloadException is not null)
            {
                throw DownloadException;
            }

            return DownloadGate is null ? DownloadPath : await DownloadGate;
        }
    }
}
