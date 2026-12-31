using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// Shell view model: owns sidebar navigation, the main toolbar commands and
/// the one caption session shared by the Live Session dashboard and Diagnostics.
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    public const string DonationAddress = "https://buymeacoffee.com/tobadagon";

    private NavigationItem? _selectedNavigationItem;
    private ViewModelBase? _currentViewModel;

    public MainViewModel(
        AppConfig config,
        IEnvironmentDiscovery discovery,
        SettingsViewModel settingsViewModel,
        IClipboardService clipboard,
        Func<ICaptionSession>? createSession,
        string unavailableReason,
        Action<Action> post,
        Func<SessionViewModel, ConversationViewModel, LanguagePairViewModel>? createLanguages = null,
        Func<LanguagePairViewModel?, ConversationViewModel, Action, Action, WelcomeViewModel>? createWelcome = null,
        Action<string>? openAddress = null,
        Action? saveConfig = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(settingsViewModel);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(unavailableReason);
        ArgumentNullException.ThrowIfNull(post);

        var conversation = new ConversationViewModel(clipboard);
        conversation.View = config.CaptionView;
        conversation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ConversationViewModel.View))
            {
                return;
            }

            config.CaptionView = conversation.View;
            try
            {
                saveConfig?.Invoke();
            }
            catch
            {
                // The in-memory choice still applies when saving fails.
            }
        };
        Session = new SessionViewModel(conversation, createSession, unavailableReason, post);

        LanguagePairViewModel? languages = createLanguages?.Invoke(Session, conversation);
        LiveSession = new LiveSessionViewModel(conversation, Session, languages);
        var diagnosticsViewModel = new DiagnosticsViewModel(Session, discovery);
        Diagnostics = diagnosticsViewModel;

        var navigationItems = new List<NavigationItem>
        {
            new("live-session", "Live Session", LiveSession),
            new("settings", "Settings", settingsViewModel),
            new("diagnostics", "Diagnostics", diagnosticsViewModel),
        };
        Action openSettings = () => SelectedNavigationItem =
            navigationItems.First(item => item.Id == "settings");
        Action openLiveSession = () => SelectedNavigationItem =
            navigationItems.First(item => item.Id == "live-session");

        if (createWelcome is not null)
        {
            WelcomeViewModel welcome = createWelcome(languages, conversation, openSettings, openLiveSession);
            navigationItems.Add(new NavigationItem("get-started", "Get started", welcome));
        }

        NavigationItems = navigationItems;
        SelectedNavigationItem = createWelcome is not null && WelcomeViewModel.ShouldShow(config)
            ? navigationItems.First(item => item.Id == "get-started")
            : navigationItems[0];

        CanDonate = openAddress is not null;
        DonateCommand = new RelayCommand(() =>
        {
            try
            {
                openAddress?.Invoke(DonationAddress);
            }
            catch
            {
                // A browser that cannot open must not disturb the call.
            }
        });

        OpenSettingsCommand = new RelayCommand(openSettings);
    }

    public IReadOnlyList<NavigationItem> NavigationItems { get; }

    /// <summary>The one caption session used by the shell, page and Diagnostics.</summary>
    public SessionViewModel Session { get; }

    /// <summary>The Live Session page view model.</summary>
    public LiveSessionViewModel LiveSession { get; }

    /// <summary>
    /// The Diagnostics view model, kept as a property so the shell can start
    /// its environment check after the window is shown.
    /// </summary>
    public DiagnosticsViewModel Diagnostics { get; }

    public NavigationItem? SelectedNavigationItem
    {
        get => _selectedNavigationItem;
        set
        {
            if (SetProperty(ref _selectedNavigationItem, value))
            {
                if (!ReferenceEquals(value?.ViewModel, LiveSession))
                {
                    LiveSession.IsCaptionsOnly = false;
                }

                CurrentViewModel = value?.ViewModel;
            }
        }
    }

    public ViewModelBase? CurrentViewModel
    {
        get => _currentViewModel;
        private set => SetProperty(ref _currentViewModel, value);
    }

    public bool CanDonate { get; }

    public ICommand DonateCommand { get; }

    public ICommand OpenSettingsCommand { get; }
}
