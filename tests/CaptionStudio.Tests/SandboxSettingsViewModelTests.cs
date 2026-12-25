using System.IO;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for the sandbox settings view model and its Settings-page integration.
/// All discovery and persistence are private in-memory fakes; no test reads or
/// writes the real configuration, registry or Sandboxie installation.
/// </summary>
public class SandboxSettingsViewModelTests
{
    private const string Checking = "Checking…";
    private const string CreateFirst = "There is no sandbox yet. Open Sandboxie-Plus, choose Sandbox, then Create New Box, then press Look again here.";
    private const string NotSetUp = "Sandboxie-Plus is not set up yet. Open it once from the Start menu and finish its setup, then press Look again.";
    private const string Choose = "Choose a sandbox.";
    private const string SaveFailed = "The settings could not be saved.";

    // ---- construction and discovery ----

    [Fact]
    public void Constructor_DoesNotDiscoverLoadOrSave_AndStartsWithSavedName()
    {
        var (config, worker) = NewConfig("Saved");
        var discovery = new FakeDiscovery(() => Found("Work"));
        var store = new FakeConfigStore();

        var vm = new SandboxSettingsViewModel(config, worker, store, discovery);

        Assert.Equal(0, discovery.CallCount);
        Assert.Equal(0, store.LoadCount);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal("Saved", vm.SelectedName);
        Assert.Equal(Checking, vm.Message);
        Assert.Empty(vm.Names);
        Assert.Equal(["Saved"], vm.DisplayNames);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshAsync_RunsOffCallingThread_AndDoesNotAutoSelectOneSandbox()
    {
        var (config, worker) = NewConfig();
        var discovery = new FakeDiscovery(() => Found("Only"));
        var vm = NewViewModel(config, worker, discovery: discovery);

        var callingThread = await RefreshOnDedicatedThread(vm);

        Assert.NotEqual(callingThread, discovery.ThreadId);
        Assert.Equal(["Only"], vm.Names);
        Assert.Null(vm.SelectedName);
        Assert.Equal(Choose, vm.Message);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshAsync_SandboxieMissing_UsesDiscoveryDetail()
    {
        var (config, worker) = NewConfig();
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(MissingSandboxie));

        await vm.RefreshAsync();

        Assert.Equal("Sandboxie-Plus was not found.", vm.Message);
        Assert.Empty(vm.Names);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task SaveAsync_SandboxieMissingWithReadableList_DoesNotSave()
    {
        var (config, worker) = NewConfig();
        var store = new FakeConfigStore();
        var vm = NewViewModel(
            config,
            worker,
            store,
            new FakeDiscovery(MissingSandboxieWithReadableList));
        await vm.RefreshAsync();
        vm.SelectedName = "Work";

        Assert.False(vm.SaveCommand.CanExecute(null));
        await vm.SaveAsync();

        Assert.Null(worker.SandboxName);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task RefreshAsync_SandboxListMissing_UsesDiscoveryDetail()
    {
        var (config, worker) = NewConfig();
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(UnreadableList));

        await vm.RefreshAsync();

        Assert.Equal(NotSetUp, vm.Message);
        Assert.Empty(vm.Names);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshAsync_EmptyReadableList_SaysCreateSandboxFirst()
    {
        var (config, worker) = NewConfig();
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(() => Found()));

        await vm.RefreshAsync();

        Assert.Equal(CreateFirst, vm.Message);
        Assert.Empty(vm.Names);
    }

    [Fact]
    public async Task RefreshAsync_DiscoveryThrows_NeverThrowsAndClearsNames()
    {
        var (config, worker) = NewConfig();
        var vm = NewViewModel(
            config,
            worker,
            discovery: new FakeDiscovery(() => throw new InvalidOperationException("boom")));

        await vm.RefreshAsync(); // must not throw

        Assert.Empty(vm.Names);
        Assert.False(vm.IsRefreshing);
        Assert.False(string.IsNullOrWhiteSpace(vm.Message));
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    // ---- selection, display and messages ----

    [Fact]
    public async Task RefreshAsync_NamesButNothingSelected_SaysChooseSandbox()
    {
        var (config, worker) = NewConfig();
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(() => Found("Work", "Play")));

        await vm.RefreshAsync();

        Assert.Equal(Choose, vm.Message);
        Assert.Null(vm.SelectedName);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshAsync_MissingSavedName_StaysSelectedAndShownButCannotBeSaved()
    {
        var (config, worker) = NewConfig("Old");
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(() => Found("New")));

        await vm.RefreshAsync();

        Assert.Equal("Old", vm.SelectedName);
        Assert.Equal(["New"], vm.Names);
        Assert.Equal(["New", "Old"], vm.DisplayNames);
        Assert.Equal("The sandbox Old was not found.", vm.Message);
        Assert.False(vm.SaveCommand.CanExecute(null));

        var displayNames = vm.DisplayNames;
        var displayNameChanges = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SandboxSettingsViewModel.DisplayNames))
            {
                displayNameChanges++;
            }
        };

        vm.SelectedName = "New";

        Assert.Same(displayNames, vm.DisplayNames);
        Assert.Equal(0, displayNameChanges);
        Assert.Equal("New", vm.SelectedName);
        Assert.Equal(string.Empty, vm.Message);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshAsync_SameNames_DoesNotChangeDisplayNames()
    {
        var (config, worker) = NewConfig("Old");
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(() => Found("New")));
        await vm.RefreshAsync();
        var displayNames = vm.DisplayNames;
        var displayNameChanges = 0;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SandboxSettingsViewModel.DisplayNames))
            {
                displayNameChanges++;
            }
        };

        await vm.RefreshAsync();

        Assert.Same(displayNames, vm.DisplayNames);
        Assert.Equal(0, displayNameChanges);
    }

    [Fact]
    public async Task SaveCommand_EnabledOnlyForDifferentDiscoveredName()
    {
        var (config, worker) = NewConfig("Work");
        var vm = NewViewModel(config, worker, discovery: new FakeDiscovery(() => Found("Work", "Play")));
        await vm.RefreshAsync();

        Assert.Equal(string.Empty, vm.Message);
        Assert.False(vm.SaveCommand.CanExecute(null));       // same as saved

        vm.SelectedName = "Play";
        Assert.True(vm.SaveCommand.CanExecute(null));        // different and discovered
        Assert.Equal(string.Empty, vm.Message);

        vm.SelectedName = "Missing";
        Assert.False(vm.SaveCommand.CanExecute(null));       // not discovered
        Assert.Equal("The sandbox Missing was not found.", vm.Message);

        vm.SelectedName = "Work";
        Assert.False(vm.SaveCommand.CanExecute(null));       // back to saved
    }

    // ---- saving ----

    [Fact]
    public async Task SaveAsync_ChangedDiscoveredName_SavesConfigurationAndShowsSaved()
    {
        var (config, worker) = NewConfig();
        var store = new FakeConfigStore();
        var vm = NewViewModel(config, worker, store, new FakeDiscovery(() => Found("Work")));
        await vm.RefreshAsync();
        vm.SelectedName = "Work";

        await vm.SaveAsync();

        Assert.Equal("Work", worker.SandboxName);
        Assert.Equal(1, store.SaveCount);
        Assert.Same(config, store.LastSaved);
        Assert.Equal("Saved.", vm.Message);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_StoreFails_RestoresOldConfigurationNameAndShowsFailure()
    {
        var (config, worker) = NewConfig("Old");
        var store = new FakeConfigStore { FailSave = true };
        var vm = NewViewModel(config, worker, store, new FakeDiscovery(() => Found("Old", "New")));
        await vm.RefreshAsync();
        vm.SelectedName = "New";

        await vm.SaveAsync();

        Assert.Equal("Old", worker.SandboxName);
        Assert.Equal("New", vm.SelectedName);                // the edit remains visible
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(SaveFailed, vm.Message);
        Assert.True(vm.SaveCommand.CanExecute(null));        // retry is still possible
        Assert.False(vm.IsSaving);
    }

    [Fact]
    public async Task SaveAsync_InvalidSelection_DoesNotSave()
    {
        var (config, worker) = NewConfig();
        var store = new FakeConfigStore();
        var vm = NewViewModel(config, worker, store, new FakeDiscovery(() => Found("Work")));
        await vm.RefreshAsync();

        await vm.SaveAsync();

        Assert.Null(worker.SandboxName);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(Choose, vm.Message);
    }

    [Fact]
    public async Task UseAsync_WithoutEarlierDiscovery_SavesSelectsAndRefreshes()
    {
        var (config, worker) = NewConfig("Old");
        var store = new FakeConfigStore();
        var discovery = new FakeDiscovery(() => Found("New"));
        var vm = NewViewModel(config, worker, store, discovery);

        Assert.True(await vm.UseAsync("New"));

        Assert.Equal("New", worker.SandboxName);
        Assert.Equal("New", vm.SavedName);
        Assert.Equal("New", vm.SelectedName);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(1, discovery.CallCount);
        Assert.Equal(["New"], vm.Names);
        Assert.False(vm.IsSaving);
    }

    [Fact]
    public async Task UseAsync_DisplayNamesContainNewNameWhenSelectionChanges()
    {
        var (config, worker) = NewConfig("Old");
        var store = new FakeConfigStore();
        var discovery = new FakeDiscovery(() => Found("New"));
        var vm = NewViewModel(config, worker, store, discovery);
        bool newNameWasDisplayed = false;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SandboxSettingsViewModel.SelectedName)
                && vm.SelectedName == "New")
            {
                newNameWasDisplayed = vm.DisplayNames.Contains("New");
            }
        };

        Assert.True(await vm.UseAsync("New"));

        Assert.True(newNameWasDisplayed);
    }

    [Fact]
    public async Task UseAsync_FailedSave_RestoresOldNameAndShowsFailure()
    {
        var (config, worker) = NewConfig("Old");
        var store = new FakeConfigStore { FailSave = true };
        var discovery = new FakeDiscovery(() => Found("New"));
        var vm = NewViewModel(config, worker, store, discovery);

        Assert.False(await vm.UseAsync("New"));

        Assert.Equal("Old", worker.SandboxName);
        Assert.Equal("Old", vm.SavedName);
        Assert.Equal("Old", vm.SelectedName);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(0, discovery.CallCount);
        Assert.Equal(SaveFailed, vm.Message);
        Assert.False(vm.IsSaving);
    }

    // ---- SettingsViewModel integration ----

    [Fact]
    public void SettingsViewModel_CreatesSandboxForSandboxedWorker_WithoutDiscovering()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var store = new FakeConfigStore();
        var discovery = new FakeDiscovery(() => Found("Work"));

        var settings = NewSettingsViewModel(config, store, discovery);

        Assert.NotNull(settings.Sandbox);
        Assert.Equal(0, discovery.CallCount);
        Assert.Equal(0, store.LoadCount);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void SettingsViewModel_NoSandboxedWorker_HasNoSandboxSettings()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        config.TranslationWorkers.Clear();

        var settings = NewSettingsViewModel(config, new FakeConfigStore(), new FakeDiscovery(() => Found("Work")));

        Assert.Null(settings.Sandbox);
    }

    // ================================================================
    // ---- helpers and fakes ----
    // ================================================================

    private static (AppConfig Config, WorkerConfiguration Worker) NewConfig(string? savedName = null)
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var worker = config.TranslationWorkers[1];
        worker.SandboxName = savedName;
        return (config, worker);
    }

    private static SandboxSettingsViewModel NewViewModel(
        AppConfig config,
        WorkerConfiguration worker,
        FakeConfigStore? store = null,
        FakeDiscovery? discovery = null) =>
        new(config, worker, store ?? new FakeConfigStore(), discovery ?? new FakeDiscovery(() => Found("Work")));

    private static SettingsViewModel NewSettingsViewModel(
        AppConfig config,
        FakeConfigStore store,
        FakeDiscovery discovery) =>
        new(
            config,
            store,
            new FakeSecretStore(),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            discovery);

    private static EnvironmentReport Found(params string[] names) =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "1.0", "Live Captions was found."),
            new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.0", "Sandboxie-Plus was found."),
            new SandboxList(true, names, $"{names.Length} sandboxes were found."));

    private static EnvironmentReport MissingSandboxie() =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "1.0", "Live Captions was found."),
            new ComponentInfo(false, null, null, "Sandboxie-Plus was not found."),
            new SandboxList(false, [], "Sandboxie.ini could not be read."));

    private static EnvironmentReport MissingSandboxieWithReadableList() =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "1.0", "Live Captions was found."),
            new ComponentInfo(false, null, null, "Sandboxie-Plus was not found."),
            new SandboxList(true, ["Work"], "1 sandbox was found."));

    private static EnvironmentReport UnreadableList() =>
        new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "1.0", "Live Captions was found."),
            new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.0", "Sandboxie-Plus was found."),
            new SandboxList(false, [], NotSetUp));

    private static async Task<int> RefreshOnDedicatedThread(SandboxSettingsViewModel vm)
    {
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            _ = RefreshAndComplete(vm, completion);
        })
        {
            IsBackground = true,
        };
        thread.Start();
        return await completion.Task;
    }

    private static async Task RefreshAndComplete(
        SandboxSettingsViewModel vm,
        TaskCompletionSource<int> completion)
    {
        var callingThread = Environment.CurrentManagedThreadId;
        try
        {
            await vm.RefreshAsync();
            completion.TrySetResult(callingThread);
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
    }

    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        private readonly Func<EnvironmentReport> _factory;
        private int _calls;

        public FakeDiscovery(Func<EnvironmentReport> factory) => _factory = factory;

        public int CallCount => Volatile.Read(ref _calls);

        public int? ThreadId { get; private set; }

        public EnvironmentReport Discover()
        {
            Interlocked.Increment(ref _calls);
            ThreadId = Environment.CurrentManagedThreadId;
            return _factory();
        }
    }

    private sealed class FakeConfigStore : IConfigStore
    {
        public int LoadCount { get; private set; }

        public int SaveCount { get; private set; }

        public AppConfig? LastSaved { get; private set; }

        public bool FailSave { get; init; }

        public AppConfig Load()
        {
            LoadCount++;
            return AppConfig.CreateDefault(@"X:\data");
        }

        public Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            LastSaved = config;
            return FailSave
                ? Task.FromException(new IOException("disk full"))
                : Task.CompletedTask;
        }
    }

    private sealed class FakeSecretStore : ISecretStore
    {
        public string? Get(string name) => null;

        public void Set(string name, string value)
        {
        }

        public void Remove(string name)
        {
        }
    }
}
