using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>The requirements shown in the "What this app needs" list.</summary>
public sealed class RequirementsViewModel : ViewModelBase
{
    private const string SandboxieId = "Sandboxie.Plus";
    private const string SandboxieWebsite = "https://github.com/sandboxie-plus/Sandboxie/releases/latest";
    private const string DiscoveryFailedMessage = "This computer could not be checked.";
    private const string OpenFailedMessage = "The page could not be opened.";

    private readonly IEnvironmentDiscovery _discovery;
    private readonly IProgramInstaller _installer;
    private readonly IProgramRunner _runner;
    private readonly Func<bool> _isSessionRunning;
    private readonly RequirementViewModel _liveCaptions;
    private readonly RequirementViewModel _english;
    private readonly RequirementViewModel _spanish;
    private readonly RequirementViewModel _sandboxie;
    private readonly RelayCommand _refreshCommand;
    private readonly RelayCommand _liveCaptionsAction;
    private readonly RelayCommand _englishAction;
    private readonly RelayCommand _spanishAction;
    private readonly RelayCommand _sandboxieAction;
    private readonly RelayCommand _sandboxieWebsite;
    private readonly RelayCommand[] _commands;
    private bool _updateAvailable;
    private bool _isBusy;
    private string _message = string.Empty;

    public RequirementsViewModel(
        IEnvironmentDiscovery discovery,
        IProgramInstaller installer,
        IProgramRunner runner,
        Func<bool> isSessionRunning)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(isSessionRunning);
        _discovery = discovery;
        _installer = installer;
        _runner = runner;
        _isSessionRunning = isSessionRunning;

        _liveCaptions = new RequirementViewModel("Windows Live Captions");
        _english = new RequirementViewModel("English speech");
        _spanish = new RequirementViewModel("Spanish speech");
        _sandboxie = new RequirementViewModel("Sandboxie-Plus");
        Items = [_liveCaptions, _english, _spanish, _sandboxie];
        foreach (RequirementViewModel row in Items)
        {
            row.Detail = "Checking…";
        }

        _liveCaptionsAction = new RelayCommand(
            () => Open("ms-settings:windowsupdate"), () => !IsBusy);
        _englishAction = new RelayCommand(
            () => Open("ms-settings:regionlanguage"), () => !IsBusy);
        _spanishAction = new RelayCommand(
            () => Open("ms-settings:regionlanguage"), () => !IsBusy);
        _sandboxieAction = new RelayCommand(
            () => _ = RunSandboxieActionAsync(), () => !IsBusy);
        _sandboxieWebsite = new RelayCommand(
            () => Open(SandboxieWebsite), () => !IsBusy);
        _refreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _commands =
        [
            _refreshCommand, _liveCaptionsAction, _englishAction, _spanishAction,
            _sandboxieAction, _sandboxieWebsite,
        ];
    }

    public IReadOnlyList<RequirementViewModel> Items { get; }

    public ICommand RefreshCommand { get; }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                foreach (RelayCommand command in _commands)
                {
                    command.RaiseCanExecuteChanged();
                }
            }
        }
    }

    /// <summary>Checks the computer again without letting discovery errors escape.</summary>
    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        Message = string.Empty;
        IsBusy = true;
        try
        {
            await RefreshCoreAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshCoreAsync()
    {
        try
        {
            EnvironmentReport report = await Task.Run(_discovery.Discover);
            ApplyReport(report);
        }
        catch
        {
            Message = DiscoveryFailedMessage;
        }
    }

    private void ApplyReport(EnvironmentReport report)
    {
        _updateAvailable = false;
        ApplySimpleRow(
            _liveCaptions, report.LiveCaptions.IsFound,
            "Needs Windows 11, version 22H2 or later.", "Open Windows Update", _liveCaptionsAction);
        ApplySimpleRow(
            _english, HasLanguage(report, "en-US"),
            "In Windows, add English (United States), open its language options and download Enhanced speech recognition.",
            "Open language settings", _englishAction);
        ApplySimpleRow(
            _spanish, HasLanguage(report, "es-MX"),
            "In Windows, add Spanish (Mexico), open its language options and download Enhanced speech recognition.",
            "Open language settings", _spanishAction);

        _sandboxie.IsReady = report.SandboxiePlus.IsFound;
        _sandboxie.Detail = report.SandboxiePlus.Detail;
        _sandboxie.WebsiteText = "Website";
        _sandboxie.WebsiteCommand = _sandboxieWebsite;
        SetSandboxieAction();
    }

    private static void ApplySimpleRow(
        RequirementViewModel row,
        bool ready,
        string missingDetail,
        string actionText,
        RelayCommand actionCommand)
    {
        row.IsReady = ready;
        row.Detail = ready ? "Installed." : missingDetail;
        row.ActionText = ready ? null : actionText;
        row.ActionCommand = ready ? null : actionCommand;
        row.WebsiteText = null;
        row.WebsiteCommand = null;
    }

    private static bool HasLanguage(EnvironmentReport report, string language) =>
        report.SpeechLanguages.Any(candidate =>
            string.Equals(candidate, language, StringComparison.OrdinalIgnoreCase));

    private void SetSandboxieAction()
    {
        _sandboxie.ActionText = !_sandboxie.IsReady
            ? "Install"
            : _updateAvailable ? "Update" : "Check for updates";
        _sandboxie.ActionCommand = _sandboxieAction;
    }

    private Task RunSandboxieActionAsync() =>
        RunInstallerAsync(!_sandboxie.IsReady
            ? InstallerAction.Install
            : _updateAvailable ? InstallerAction.Update : InstallerAction.Check);

    private async Task RunInstallerAsync(InstallerAction action)
    {
        if (IsBusy)
        {
            return;
        }

        if (action is not InstallerAction.Check && _isSessionRunning())
        {
            Message = "Press Stop first, then try again.";
            return;
        }

        IsBusy = true;
        try
        {
            Message = action switch
            {
                InstallerAction.Install => "Installing Sandboxie-Plus. Windows may ask for your permission.",
                InstallerAction.Update => "Updating Sandboxie-Plus. Windows may ask for your permission.",
                _ => "Looking for updates…",
            };

            InstallResult result;
            if (action == InstallerAction.Install)
            {
                result = await _installer.InstallAsync(SandboxieId, CancellationToken.None);
            }
            else if (action == InstallerAction.Update)
            {
                result = await _installer.UpdateAsync(SandboxieId, CancellationToken.None);
            }
            else
            {
                result = await _installer.CheckForUpdateAsync(SandboxieId, CancellationToken.None);
            }

            string resultMessage = ResultMessage(result);
            if (action == InstallerAction.Check)
            {
                _updateAvailable = result == InstallResult.UpdateAvailable;
                SetSandboxieAction();
            }

            Message = resultMessage;
            if (action is not InstallerAction.Check)
            {
                await RefreshCoreAsync();
                Message = resultMessage;
            }
        }
        catch
        {
            Message = ResultMessage(InstallResult.Failed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string ResultMessage(InstallResult result) => result switch
    {
        InstallResult.Done => "Sandboxie-Plus is ready.",
        InstallResult.AlreadyCurrent => "You have the newest version.",
        InstallResult.UpdateAvailable => "A newer version is available.",
        InstallResult.Cancelled => "The installation was cancelled.",
        InstallResult.RestartNeeded => "Restart the computer to finish.",
        InstallResult.InUse => "Close Sandboxie-Plus and try again.",
        InstallResult.NoInternet => "There is no internet connection.",
        InstallResult.Blocked => "This computer does not allow the installation.",
        InstallResult.InstallerMissing => "Windows cannot install it by itself here. Use the Website button.",
        _ => "It did not work. Try again, or use the Website button.",
    };

    private void Open(string address)
    {
        try
        {
            _runner.Open(address);
        }
        catch
        {
            Message = OpenFailedMessage;
        }
    }

    private enum InstallerAction
    {
        Install,
        Update,
        Check,
    }
}
