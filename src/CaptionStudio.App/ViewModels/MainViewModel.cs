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
        Func<SessionViewModel, ConversationViewModel, LanguagePairViewModel>? createLanguages = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(settingsViewModel);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(unavailableReason);
        ArgumentNullException.ThrowIfNull(post);

        var conversation = new ConversationViewModel(clipboard);
        Session = new SessionViewModel(conversation, createSession, unavailableReason, post);

        LanguagePairViewModel? languages = createLanguages?.Invoke(Session, conversation);
        LiveSession = new LiveSessionViewModel(conversation, Session, languages);
        var diagnosticsViewModel = new DiagnosticsViewModel(Session, discovery);
        Diagnostics = diagnosticsViewModel;

        NavigationItems =
        [
            new NavigationItem("live-session", "Live Session", LiveSession),
            new NavigationItem("settings", "Settings", settingsViewModel),
            new NavigationItem("diagnostics", "Diagnostics", diagnosticsViewModel),
        ];

        SelectedNavigationItem = NavigationItems[0];

        OpenSettingsCommand = new RelayCommand(() => SelectedNavigationItem = NavigationItems.First(item => item.Id == "settings"));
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

    public ICommand OpenSettingsCommand { get; }
}
