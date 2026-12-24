using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;
using CaptionStudio.App.ViewModels;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="SettingsViewModel"/>: one translation settings view
/// model per configured worker, in order; creating it saves nothing and
/// calls no provider; the placeholder sections are exactly the two that
/// are still missing. Also checks that <see cref="MainViewModel"/> shows the
/// given settings view model on its settings page. Every test uses private
/// in-memory fakes; nothing touches the disk, the network or the real system.
/// </summary>
public class SettingsViewModelTests
{
    private static SettingsViewModel NewViewModel(
        FakeConfigStore? configStore = null,
        FakeSecretStore? secrets = null,
        CountingProviderFactory? providers = null)
    {
        configStore ??= new FakeConfigStore();
        secrets ??= new FakeSecretStore();
        providers ??= new CountingProviderFactory();
        return new SettingsViewModel(
            AppConfig.CreateDefault(@"X:\data"),
            configStore,
            secrets,
            providers.Create,
            _ => throw new InvalidOperationException("No provider should be created by these tests."),
            _ => throw new InvalidOperationException("No provider should be created by these tests."),
            new FakeDiscovery());
    }

    // ---- the translation entries ----

    [Fact]
    public void Constructor_CreatesOneEntryPerWorker_WithTheRightTitlesInOrder()
    {
        var vm = NewViewModel();

        Assert.Equal(2, vm.Translations.Count);
        Assert.Equal("English → Spanish", vm.Translations[0].Title);
        Assert.Equal("Spanish → English", vm.Translations[1].Title);
    }

    [Fact]
    public void Constructor_SavesNothing_AndCallsNoProvider()
    {
        var configStore = new FakeConfigStore();
        var secrets = new FakeSecretStore();
        var providers = new CountingProviderFactory();

        _ = NewViewModel(configStore, secrets, providers);

        Assert.Equal(0, configStore.SaveCount);
        Assert.Empty(secrets.SetNames);
        Assert.Equal(0, providers.CallCount);
    }

    // ---- the placeholder sections ----

    [Fact]
    public void Sections_AreExactlyTheTwoStillMissing()
    {
        var vm = NewViewModel();

        Assert.Equal(
            ["Audio Devices", "General Settings"],
            vm.Sections.Select(section => section.Title));
        Assert.All(vm.Sections, section => Assert.EndsWith("Not available yet.", section.Description));
    }

    // ---- the shell shows the given settings view model ----

    [Fact]
    public void MainViewModel_ShowsTheGivenSettingsViewModel_OnItsSettingsPage()
    {
        var settings = NewViewModel();
        var main = new MainViewModel(AppConfig.CreateDefault(@"X:\data"), new FakeDiscovery(), settings, new FakeClipboard(), null, "Not available in this test.", action => action());

        main.OpenSettingsCommand.Execute(null);

        Assert.Same(settings, main.CurrentViewModel);
        Assert.Same(settings, main.NavigationItems.First(item => item.Id == "settings").ViewModel);
    }

    // ================================================================
    // ---- fakes ----
    // ================================================================

    /// <summary>An in-memory configuration store that counts saves.</summary>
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

    /// <summary>An in-memory secret store that records every call.</summary>
    private sealed class FakeSecretStore : ISecretStore
    {
        private readonly Dictionary<string, string> _values = new();

        public List<string> SetNames { get; } = [];

        public string? Get(string name) => _values.GetValueOrDefault(name);

        public void Set(string name, string value)
        {
            SetNames.Add(name);
            _values[name] = value;
        }

        public void Remove(string name) => _values.Remove(name);
    }

    /// <summary>A provider factory that counts calls and never returns a provider.</summary>
    private sealed class CountingProviderFactory
    {
        public int CallCount { get; private set; }

        public ITranslationProvider Create(ChatProviderOptions options)
        {
            CallCount++;
            throw new InvalidOperationException("No provider should be created by these tests.");
        }
    }

    /// <summary>A fake discovery that returns an "everything found" report.</summary>
    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        public EnvironmentReport Discover() => new(
            new ComponentInfo(true, @"X:\Win\System32\LiveCaptions.exe", "10.2501.15.0", "found."),
            new ComponentInfo(true, @"X:\Apps\Sandboxie-Plus\Start.exe", "1.15.12", "found."),
            new SandboxList(true, ["Work"], "1 sandbox was found."));
    }
}