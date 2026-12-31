using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Captions;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="MainViewModel"/>: the shared session, navigation order,
/// the Live Session page and the initial conversation. Every test uses a private
/// fake discovery and a configuration for a non-existent directory; nothing
/// touches the real system.
/// </summary>
public class MainViewModelTests
{
    private const string UnavailableReason = "Starting captions from the app is not built yet.";

    private static MainViewModel NewViewModel(
        IEnvironmentDiscovery discovery,
        Func<ICaptionSession>? createSession = null,
        Action<string>? openAddress = null,
        AppConfig? config = null,
        Action? saveConfig = null)
    {
        config ??= AppConfig.CreateDefault(@"X:\data");
        var settings = new SettingsViewModel(
            config,
            new FakeConfigStore(),
            new FakeSecretStore(),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            discovery);
        return new(
            config,
            discovery,
            settings,
            new FakeClipboard(),
            createSession,
            createSession is null ? UnavailableReason : string.Empty,
            action => action(),
            openAddress: openAddress,
            saveConfig: saveConfig);
    }

    private static MainViewModel NewViewModelWithWelcome(AppConfig config, Action? saveConfig = null)
    {
        var discovery = new FakeDiscovery();
        var store = new FakeConfigStore();
        var settings = new SettingsViewModel(
            config,
            store,
            new FakeSecretStore(),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            _ => throw new InvalidOperationException("No provider should be created."),
            discovery);
        var requirements = new RequirementsViewModel(
            discovery,
            new FakeInstaller(),
            new FakeRunner(),
            () => false);

        return new(
            config,
            discovery,
            settings,
            new FakeClipboard(),
            null,
            UnavailableReason,
            action => action(),
            createWelcome: (languages, conversation, openSettings, openLiveSession) => new WelcomeViewModel(
                config,
                store,
                languages,
                conversation,
                requirements,
                settings.Translations,
                openSettings,
                openLiveSession),
            saveConfig: saveConfig);
    }

    // ---- the constructor never starts a discovery ----

    [Fact]
    public void Constructor_DoesNotRunDiscovery()
    {
        var discovery = new FakeDiscovery();

        _ = NewViewModel(discovery);

        Assert.Equal(0, discovery.CallCount);
    }

    [Fact]
    public void DonateCommand_OpensDonationAddressOnce()
    {
        var addresses = new List<string>();
        var vm = NewViewModel(new FakeDiscovery(), openAddress: addresses.Add);

        vm.DonateCommand.Execute(null);

        Assert.Equal(MainViewModel.DonationAddress, Assert.Single(addresses));
    }

    [Fact]
    public void DonateCommand_SwallowsOpenAddressExceptions()
    {
        var vm = NewViewModel(
            new FakeDiscovery(),
            openAddress: _ => throw new InvalidOperationException("Browser unavailable."));

        vm.DonateCommand.Execute(null);
    }

    [Fact]
    public void CanDonate_ReflectsWhetherOpenAddressWasProvided()
    {
        Assert.False(NewViewModel(new FakeDiscovery()).CanDonate);
        Assert.True(NewViewModel(new FakeDiscovery(), openAddress: _ => { }).CanDonate);
    }

    // ---- the unavailable session ----

    [Fact]
    public void UnavailableSession_DisablesStartAndStopAndKeepsReason()
    {
        var vm = NewViewModel(new FakeDiscovery());
        var liveSession = Assert.IsType<LiveSessionViewModel>(vm.CurrentViewModel);

        Assert.False(vm.Session.StartCommand.CanExecute(null));
        Assert.False(vm.Session.StopCommand.CanExecute(null));
        Assert.Equal(UnavailableReason, vm.Session.Message);
        Assert.Same(vm.Session, liveSession.Session);
    }

    // ---- one fake session drives the shell, page and diagnostics ----

    [Fact]
    public void FakeSession_StartAndStop_UpdateShellPageAndDiagnostics()
    {
        var session = new FakeCaptionSession();
        var vm = NewViewModel(new FakeDiscovery(), () => session);
        var liveSession = Assert.IsType<LiveSessionViewModel>(vm.CurrentViewModel);
        var row = Assert.Single(vm.Diagnostics.ServiceStatusItems);

        Assert.Same(vm.Session, liveSession.Session);
        Assert.True(vm.Session.StartCommand.CanExecute(null));
        vm.Session.StartCommand.Execute(null);

        Assert.Equal(1, session.StartCount);
        Assert.Equal(ServiceState.Running, vm.Session.State);
        Assert.Equal("Running", vm.Session.StatusText);
        Assert.Equal("Running", liveSession.Session.StatusText);
        Assert.Equal(ServiceState.Running, row.State);
        Assert.Equal("Running", row.StatusText);
        Assert.True(vm.Session.StopCommand.CanExecute(null));

        vm.Session.StopCommand.Execute(null);

        Assert.Equal(1, session.StopCount);
        Assert.Equal(1, session.DisposeCount);
        Assert.Equal(ServiceState.Disconnected, vm.Session.State);
        Assert.Equal("Stopped", vm.Session.StatusText);
        Assert.Equal("Stopped", liveSession.Session.StatusText);
        Assert.Equal(ServiceState.Disconnected, row.State);
        Assert.Equal("Stopped", row.StatusText);
    }

    // ---- navigation ----

    [Fact]
    public void OpenSettingsCommand_SelectsTheSettingsPage()
    {
        var vm = NewViewModel(new FakeDiscovery());

        vm.OpenSettingsCommand.Execute(null);

        Assert.Equal("settings", vm.SelectedNavigationItem?.Id);
        Assert.IsType<SettingsViewModel>(vm.CurrentViewModel);
    }

    [Fact]
    public void NavigationItems_AreTheThreePagesInOrder()
    {
        var vm = NewViewModel(new FakeDiscovery());

        Assert.Equal(
            ["live-session", "settings", "diagnostics"],
            vm.NavigationItems.Select(item => item.Id));
        Assert.Equal(
            ["Live Session", "Settings", "Diagnostics"],
            vm.NavigationItems.Select(item => item.Title));
        Assert.Equal("live-session", vm.SelectedNavigationItem?.Id);
    }

    [Fact]
    public void NavigationItems_WithWelcomeFactory_AppendsGetStartedAndSelectsItWhenNeeded()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var vm = NewViewModelWithWelcome(config);

        Assert.Equal(
            ["live-session", "settings", "diagnostics", "get-started"],
            vm.NavigationItems.Select(item => item.Id));
        Assert.Equal("Get started", vm.NavigationItems[^1].Title);
        Assert.Equal("get-started", vm.SelectedNavigationItem?.Id);
        Assert.IsType<WelcomeViewModel>(vm.CurrentViewModel);
    }

    [Fact]
    public void NavigationItems_WithWelcomeFactory_SelectsLiveSessionWhenWelcomeIsNotNeeded()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        config.General.WelcomeDone = true;
        var vm = NewViewModelWithWelcome(config);

        Assert.Equal(
            ["live-session", "settings", "diagnostics", "get-started"],
            vm.NavigationItems.Select(item => item.Id));
        Assert.Equal("live-session", vm.SelectedNavigationItem?.Id);
        Assert.Same(vm.LiveSession, vm.CurrentViewModel);
    }

    [Fact]
    public void Welcome_UsesSharedConversationForCaptionViewChoice()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var saveCount = 0;
        var vm = NewViewModelWithWelcome(config, () => saveCount++);
        var welcome = Assert.IsType<WelcomeViewModel>(vm.NavigationItems[^1].ViewModel);

        welcome.UseOriginalOnlyCommand.Execute(null);

        Assert.Equal(CaptionView.OriginalOnly, vm.LiveSession.Conversation.View);
        Assert.Equal(CaptionView.OriginalOnly, config.CaptionView);
        Assert.Equal(1, saveCount);
    }

    // ---- the live session page ----

    [Fact]
    public void LiveSession_HostsTheSharedSession()
    {
        var vm = NewViewModel(new FakeDiscovery());
        var liveSession = Assert.IsType<LiveSessionViewModel>(vm.CurrentViewModel);

        Assert.Same(vm.Session, liveSession.Session);
        Assert.NotNull(liveSession.Conversation);
    }

    [Fact]
    public void LiveSession_ConversationStartsEmpty()
    {
        var vm = NewViewModel(new FakeDiscovery());
        var liveSession = Assert.IsType<LiveSessionViewModel>(vm.CurrentViewModel);
        var conversation = liveSession.Conversation;

        Assert.Empty(conversation.Entries);
        Assert.Equal(string.Empty, conversation.PendingText);
        Assert.False(conversation.HasContent);
        Assert.True(conversation.IsFollowing);
    }

    [Fact]
    public void Constructor_WithSavedOriginalOnly_RestoresViewWithoutSaving()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        config.CaptionView = CaptionView.OriginalOnly;
        int saveCount = 0;

        var vm = NewViewModel(
            new FakeDiscovery(),
            config: config,
            saveConfig: () => saveCount++);

        Assert.Equal(CaptionView.OriginalOnly, vm.LiveSession.Conversation.View);
        Assert.Equal(0, saveCount);
    }

    [Fact]
    public void ViewChange_UpdatesConfigBeforeSavingOnce()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        CaptionView? viewAtSave = null;
        int saveCount = 0;
        var vm = NewViewModel(
            new FakeDiscovery(),
            config: config,
            saveConfig: () =>
            {
                saveCount++;
                viewAtSave = config.CaptionView;
            });

        vm.LiveSession.Conversation.View = CaptionView.OriginalOnly;

        Assert.Equal(CaptionView.OriginalOnly, config.CaptionView);
        Assert.Equal(CaptionView.OriginalOnly, viewAtSave);
        Assert.Equal(1, saveCount);
    }

    [Fact]
    public void ViewChange_WithThrowingSave_KeepsTheChoice()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var vm = NewViewModel(
            new FakeDiscovery(),
            config: config,
            saveConfig: () => throw new InvalidOperationException("Save failed."));

        vm.LiveSession.Conversation.View = CaptionView.TranslationOnly;

        Assert.Equal(CaptionView.TranslationOnly, vm.LiveSession.Conversation.View);
        Assert.Equal(CaptionView.TranslationOnly, config.CaptionView);
    }

    [Fact]
    public void ViewChange_WithoutSaveCallback_AppliesTheChoice()
    {
        var config = AppConfig.CreateDefault(@"X:\data");
        var vm = NewViewModel(new FakeDiscovery(), config: config);

        vm.LiveSession.Conversation.View = CaptionView.OriginalOnly;

        Assert.Equal(CaptionView.OriginalOnly, vm.LiveSession.Conversation.View);
        Assert.Equal(CaptionView.OriginalOnly, config.CaptionView);
    }

    [Fact]
    public void Diagnostics_ListsOneCaptionSessionRow()
    {
        var vm = NewViewModel(new FakeDiscovery());

        var row = Assert.Single(vm.Diagnostics.ServiceStatusItems);
        Assert.Equal("Live captions and translation", row.ServiceName);
    }

    private sealed class FakeInstaller : IProgramInstaller
    {
        public Task<InstallResult> InstallAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.Done);

        public Task<InstallResult> UpdateAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.Done);

        public Task<InstallResult> CheckForUpdateAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(InstallResult.AlreadyCurrent);
    }

    private sealed class FakeRunner : IProgramRunner
    {
        public Task<int> RunAsync(
            string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No real program may be started by these tests.");

        public void Open(string address)
        {
        }
    }

    /// <summary>
    /// A fake <see cref="IEnvironmentDiscovery"/> that counts calls and returns
    /// an "everything found" report; the tests never let it run.
    /// </summary>
    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        private int _calls;

        public int CallCount => Volatile.Read(ref _calls);

        public EnvironmentReport Discover()
        {
            Interlocked.Increment(ref _calls);
            return new(
                new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "10.2501.15.0", "found."),
                new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.15.12", "found."),
                new SandboxList(true, ["Work"], "1 sandbox was found."));
        }
    }

    /// <summary>An in-memory configuration store; nothing touches the disk.</summary>
    private sealed class FakeConfigStore : IConfigStore
    {
        public int SaveCount { get; private set; }

        public AppConfig Load() => AppConfig.CreateDefault(@"X:\data");

        public Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    /// <summary>An in-memory secret store; nothing touches DPAPI or the disk.</summary>
    private sealed class FakeSecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new();

        public string? Get(string name) => _values.GetValueOrDefault(name);

        public void Set(string name, string value) => _values[name] = value;

        public void Remove(string name) => _values.Remove(name);
    }
}

/// <summary>An in-memory caption session used only by view-model tests.</summary>
internal sealed class FakeCaptionSession : ICaptionSession
{
    public LanguageMode Mode { get; set; }

    public bool TranslationEnabled { get; set; } = true;

    public event EventHandler<AcceptedSentence>? SentenceAccepted;

    public event EventHandler<TranslatedSegment>? SentenceTranslated;

    public event EventHandler<PendingCaption>? PendingChanged;

    public event EventHandler<PendingTranslation>? PendingTranslated;

    public event EventHandler<Exception>? Failed;

    public int StartCount { get; private set; }

    public int StopCount { get; private set; }

    public int DisposeCount { get; private set; }

    public bool HasSubscribers =>
        SentenceAccepted is not null
        || SentenceTranslated is not null
        || PendingChanged is not null
        || PendingTranslated is not null
        || Failed is not null;

    public Task StartAsync()
    {
        StartCount++;
        return Task.CompletedTask;
    }

    public Task StopAsync()
    {
        StopCount++;
        return Task.CompletedTask;
    }

    public Task SetEngineHiddenAsync(bool hidden) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }

    public void Fail(Exception error) => Failed?.Invoke(this, error);
}
