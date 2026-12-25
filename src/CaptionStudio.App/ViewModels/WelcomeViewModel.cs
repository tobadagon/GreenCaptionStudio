using System.ComponentModel;
using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>Guides a new user through languages, requirements and translation.</summary>
public sealed class WelcomeViewModel : ViewModelBase
{
    private const string SaveFailedMessage = "The settings could not be saved.";

    private readonly AppConfig _config;
    private readonly IConfigStore _store;
    private readonly Action _openLiveSession;
    private readonly RelayCommand _useFreeGoogleCommand;
    private readonly RelayCommand _finishCommand;
    private bool _isBusy;
    private string _message = string.Empty;

    public WelcomeViewModel(
        AppConfig config,
        IConfigStore store,
        LanguagePairViewModel? languages,
        RequirementsViewModel requirements,
        IReadOnlyList<TranslationSettingsViewModel> translations,
        Action openSettings,
        Action openLiveSession)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(translations);
        ArgumentNullException.ThrowIfNull(openSettings);
        ArgumentNullException.ThrowIfNull(openLiveSession);

        _config = config;
        _store = store;
        _openLiveSession = openLiveSession;
        Languages = languages;
        Requirements = requirements;
        Translations = translations;

        _useFreeGoogleCommand = new RelayCommand(
            () => _ = UseFreeGoogleAsync(), () => !IsBusy);
        OpenSettingsCommand = new RelayCommand(openSettings);
        _finishCommand = new RelayCommand(
            () => _ = FinishAsync(), () => AreRequirementsReady && IsTranslationReady);
        SkipCommand = new RelayCommand(openLiveSession);

        foreach (RequirementViewModel row in requirements.Items)
        {
            row.PropertyChanged += OnRequirementPropertyChanged;
        }

        foreach (TranslationSettingsViewModel translation in translations)
        {
            translation.PropertyChanged += OnTranslationPropertyChanged;
        }
    }

    public LanguagePairViewModel? Languages { get; }

    public RequirementsViewModel Requirements { get; }

    public IReadOnlyList<TranslationSettingsViewModel> Translations { get; }

    public bool AreRequirementsReady =>
        Requirements.Items.Count > 0 && Requirements.Items.All(row => row.IsReady);

    public bool IsTranslationReady =>
        _config.TranslationWorkers.All(worker => worker.Translation.IsConfigured);

    public string TranslationText => IsTranslationReady
        ? "Translation is set up. You can change it in Settings."
        : "Choose how the captions are translated.";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                _useFreeGoogleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public ICommand UseFreeGoogleCommand => _useFreeGoogleCommand;

    public ICommand OpenSettingsCommand { get; }

    public ICommand FinishCommand => _finishCommand;

    public ICommand SkipCommand { get; }

    public static bool ShouldShow(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return !config.General.WelcomeDone
            && config.TranslationWorkers.Any(worker => !worker.Translation.IsConfigured);
    }

    private async Task UseFreeGoogleAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Message = string.Empty;
        try
        {
            foreach (TranslationSettingsViewModel translation in Translations)
            {
                try
                {
                    translation.Service = TranslationServiceKind.GoogleFree;
                    await translation.SaveAsync();
                }
                catch
                {
                    // A failed worker must not prevent the remaining workers from being saved.
                }
            }
        }
        finally
        {
            Refresh();
            IsBusy = false;
            Message = IsTranslationReady ? string.Empty : SaveFailedMessage;
        }
    }

    private async Task FinishAsync()
    {
        if (!AreRequirementsReady || !IsTranslationReady)
        {
            return;
        }

        _config.General.WelcomeDone = true;
        try
        {
            await _store.SaveAsync(_config);
        }
        catch
        {
            // The in-memory choice still applies; a later start may show the page again.
        }

        _openLiveSession();
    }

    private void OnRequirementPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RequirementViewModel.IsReady))
        {
            Refresh();
        }
    }

    private void OnTranslationPropertyChanged(object? sender, PropertyChangedEventArgs args) => Refresh();

    private void Refresh()
    {
        OnPropertyChanged(nameof(AreRequirementsReady));
        OnPropertyChanged(nameof(IsTranslationReady));
        OnPropertyChanged(nameof(TranslationText));
        _useFreeGoogleCommand.RaiseCanExecuteChanged();
        _finishCommand.RaiseCanExecuteChanged();
    }
}
