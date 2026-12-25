using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Setup;

namespace CaptionStudio.App.ViewModels;

/// <summary>The requirements shown in the "What this app needs" list.</summary>
public sealed class RequirementsViewModel : ViewModelBase
{
    private const string SandboxieId = "Sandboxie.Plus";
    private const string SandboxieWebsite = "https://github.com/sandboxie-plus/Sandboxie/releases/latest";
    private const string DiscoveryFailedMessage = "This computer could not be checked.";
    private const string OpenFailedMessage = "The page could not be opened.";
    private const string SandboxNotSetUpDetail = "Installed, but its sandbox is not set up yet.";
    private const string SandboxSetupMessage = "Setting up the sandbox…";
    private const string SandboxSetupFailedMessage = "The sandbox could not be set up. Open Sandboxie-Plus once, then press Set up for me.";
    private const string SandboxSaveFailedMessage = "The settings could not be saved.";

    private readonly IEnvironmentDiscovery _discovery;
    private readonly IProgramInstaller _installer;
    private readonly IProgramRunner _runner;
    private readonly Func<bool> _isSessionRunning;
    private readonly Func<(CaptionLanguage First, CaptionLanguage Second)>? _readLanguages;
    private readonly ISandboxSetup? _sandboxSetup;
    private readonly Func<string?>? _readSandboxName;
    private readonly Func<string, Task<bool>>? _useSandbox;
    private EnvironmentReport? _lastReport;
    private string? _savedSandboxName;
    private bool _automaticSetupTried;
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
    private bool _isInstalling;
    private string _message = string.Empty;

    public RequirementsViewModel(
        IEnvironmentDiscovery discovery,
        IProgramInstaller installer,
        IProgramRunner runner,
        Func<bool> isSessionRunning,
        Func<(CaptionLanguage First, CaptionLanguage Second)>? readLanguages = null,
        ISandboxSetup? sandboxSetup = null,
        Func<string?>? readSandboxName = null,
        Func<string, Task<bool>>? useSandbox = null)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(isSessionRunning);
        _discovery = discovery;
        _installer = installer;
        _runner = runner;
        _isSessionRunning = isSessionRunning;
        _readLanguages = readLanguages;
        _sandboxSetup = sandboxSetup;
        _readSandboxName = readSandboxName;
        _useSandbox = useSandbox;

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

    private bool SandboxIntegrationEnabled =>
        _sandboxSetup is not null && _readSandboxName is not null && _useSandbox is not null;

    private bool SandboxSetupNeeded =>
        SandboxIntegrationEnabled
        && _lastReport?.SandboxiePlus.IsFound == true
        && !_sandboxie.IsReady;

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

    /// <summary>Whether Sandboxie-Plus is being installed or updated.</summary>
    public bool IsInstalling
    {
        get => _isInstalling;
        private set => SetProperty(ref _isInstalling, value);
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
            if (SandboxIntegrationEnabled)
            {
                await RunSandboxSetupAsync(SandboxSetupTrigger.Refresh, busyAlreadySet: true);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshCoreAsync()
    {
        _lastReport = null;
        try
        {
            EnvironmentReport report = await Task.Run(_discovery.Discover);
            ApplyReport(report);
        }
        catch
        {
            _lastReport = null;
            Message = DiscoveryFailedMessage;
        }
    }

    private void ApplyReport(EnvironmentReport report)
    {
        _lastReport = report;
        _savedSandboxName = SandboxIntegrationEnabled ? _readSandboxName!() : null;
        _updateAvailable = false;
        (CaptionLanguage first, CaptionLanguage second) = _readLanguages?.Invoke()
            ?? (CaptionLanguages.Find("en-US")!, CaptionLanguages.Find("es-MX")!);
        _english.Name = $"{first.ShortName} speech";
        _spanish.Name = $"{second.ShortName} speech";
        ApplySimpleRow(
            _liveCaptions, report.LiveCaptions.IsFound,
            "Needs Windows 11, version 22H2 or later.", "Open Windows Update", _liveCaptionsAction);
        ApplySimpleRow(
            _english, HasLanguage(report, first.Code),
            $"In Windows, add {first.Name}, open its language options and download Enhanced speech recognition.",
            "Open language settings", _englishAction);
        ApplySimpleRow(
            _spanish, HasLanguage(report, second.Code),
            $"In Windows, add {second.Name}, open its language options and download Enhanced speech recognition.",
            "Open language settings", _spanishAction);

        bool sandboxFound = report.SandboxiePlus.IsFound;
        bool savedSandboxExists = HasSavedSandbox();
        _sandboxie.IsReady = SandboxIntegrationEnabled
            ? sandboxFound && savedSandboxExists
            : sandboxFound;
        _sandboxie.Detail = SandboxIntegrationEnabled && sandboxFound && !savedSandboxExists
            ? SandboxNotSetUpDetail
            : report.SandboxiePlus.Detail;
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

    private bool HasSavedSandbox()
    {
        string? savedName = _savedSandboxName;
        if (string.IsNullOrWhiteSpace(savedName) || _lastReport is null)
        {
            return false;
        }

        return _lastReport.Sandboxes.Names.Any(name =>
            string.Equals(name, savedName, StringComparison.OrdinalIgnoreCase));
    }

    private void SetSandboxieAction()
    {
        _sandboxie.ActionText = SandboxSetupNeeded
            ? "Set up for me"
            : !_sandboxie.IsReady
                ? "Install"
                : _updateAvailable ? "Update" : "Check for updates";
        _sandboxie.ActionCommand = _sandboxieAction;
    }

    private Task RunSandboxieActionAsync() =>
        SandboxSetupNeeded
            ? RunSandboxSetupAsync(SandboxSetupTrigger.Manual)
            : RunInstallerAsync(!_sandboxie.IsReady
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
        IsInstalling = action is not InstallerAction.Check;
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
                if ((result is InstallResult.Done or InstallResult.AlreadyCurrent)
                    && SandboxSetupNeeded)
                {
                    await RunSandboxSetupAsync(SandboxSetupTrigger.AfterInstall, busyAlreadySet: true);
                }
            }
        }
        catch
        {
            Message = ResultMessage(InstallResult.Failed);
        }
        finally
        {
            IsInstalling = false;
            IsBusy = false;
        }
    }

    private async Task RunSandboxSetupAsync(
        SandboxSetupTrigger trigger,
        bool busyAlreadySet = false)
    {
        if (trigger == SandboxSetupTrigger.Manual && IsBusy)
        {
            return;
        }

        try
        {
            if (_isSessionRunning())
            {
                if (trigger == SandboxSetupTrigger.Manual)
                {
                    Message = "Press Stop first, then try again.";
                }

                return;
            }

            if (trigger == SandboxSetupTrigger.Refresh)
            {
                if (_automaticSetupTried || !CanRunAutomaticSetup())
                {
                    return;
                }

                _automaticSetupTried = true;
            }
        }
        catch
        {
            if (trigger == SandboxSetupTrigger.Manual)
            {
                Message = SandboxSetupFailedMessage;
            }

            return;
        }

        if (!busyAlreadySet)
        {
            IsBusy = true;
        }

        IsInstalling = true;
        Message = SandboxSetupMessage;
        SandboxSetupResult result = SandboxSetupResult.Failed;
        bool saved = false;
        try
        {
            try
            {
                result = await _sandboxSetup!.EnsureAsync(CancellationToken.None);
            }
            catch
            {
                result = SandboxSetupResult.Failed;
            }

            if (result == SandboxSetupResult.Ready)
            {
                try
                {
                    saved = await _useSandbox!(SandboxieSetup.BoxName);
                }
                catch
                {
                    saved = false;
                }
            }

            await RefreshCoreAsync();
        }
        catch
        {
            result = SandboxSetupResult.Failed;
        }
        finally
        {
            Message = result != SandboxSetupResult.Ready
                ? SandboxSetupFailedMessage
                : saved ? "Sandboxie-Plus is ready." : SandboxSaveFailedMessage;
            IsInstalling = false;
            if (!busyAlreadySet)
            {
                IsBusy = false;
            }
        }
    }

    private bool CanRunAutomaticSetup() =>
        SandboxSetupNeeded && string.IsNullOrWhiteSpace(_savedSandboxName);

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

    private enum SandboxSetupTrigger
    {
        Manual,
        Refresh,
        AfterInstall,
    }

    private enum InstallerAction
    {
        Install,
        Update,
        Check,
    }
}
