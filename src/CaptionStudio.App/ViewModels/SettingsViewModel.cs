using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for the Settings view. The translation directions are real,
/// working settings (one <see cref="TranslationSettingsViewModel"/> per
/// worker, in configuration order), with sandbox settings for the sandboxed
/// worker. The remaining sections are honest placeholders until their
/// functionality is implemented.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    public SettingsViewModel(
        AppConfig config,
        IConfigStore configStore,
        ISecretStore secrets,
        Func<ChatProviderOptions, ITranslationProvider> createProvider,
        Func<GoogleProviderOptions, ITranslationProvider> createGoogleProvider,
        Func<TimeSpan, ITranslationProvider> createGoogleFreeProvider,
        IEnvironmentDiscovery discovery,
        RequirementsViewModel? requirements = null,
        AppUpdateViewModel? appUpdate = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(createProvider);
        ArgumentNullException.ThrowIfNull(createGoogleProvider);
        ArgumentNullException.ThrowIfNull(createGoogleFreeProvider);
        ArgumentNullException.ThrowIfNull(discovery);

        // One view model per configured worker, in that order. Creating them
        // saves nothing, decrypts nothing for display and touches no network;
        // the network is used only by an explicit Test.
        Translations =
        [
            .. config.TranslationWorkers.Select(worker => new TranslationSettingsViewModel(
                config, worker, configStore, secrets, createProvider, createGoogleProvider, createGoogleFreeProvider)),
        ];

        var sandboxedWorker = config.TranslationWorkers.FirstOrDefault(
            worker => worker.LaunchProfile == LaunchProfile.Sandboxed);
        Sandbox = sandboxedWorker is null
            ? null
            : new SandboxSettingsViewModel(config, sandboxedWorker, configStore, discovery);
        Requirements = requirements;
        AppUpdate = appUpdate;

        Sections =
        [
            new SettingsSection(
                "Audio Devices",
                "Choose the audio input device used by each service. Not available yet."),
            new SettingsSection(
                "General Settings",
                "Startup behaviour, history retention and other application preferences. Not available yet."),
        ];
    }

    /// <summary>
    /// The translation settings, one per configured worker, in configuration
    /// order.
    /// </summary>
    public IReadOnlyList<TranslationSettingsViewModel> Translations { get; }

    /// <summary>Sandbox settings for the sandboxed worker, or null when none is configured.</summary>
    public SandboxSettingsViewModel? Sandbox { get; }

    /// <summary>What this app needs, or null when requirements were not provided.</summary>
    public RequirementsViewModel? Requirements { get; }

    /// <summary>The app update card, or null when updates were not provided.</summary>
    public AppUpdateViewModel? AppUpdate { get; }

    /// <summary>Refreshes the language-dependent titles of every translation card.</summary>
    public void RefreshLanguages()
    {
        foreach (TranslationSettingsViewModel translation in Translations)
        {
            translation.RefreshLanguages();
        }
    }

    /// <summary>The sections that are still placeholders.</summary>
    public IReadOnlyList<SettingsSection> Sections { get; }
}