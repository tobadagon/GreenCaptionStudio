using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>Checks for an app update and starts the downloaded setup.</summary>
public sealed class AppUpdateViewModel : ViewModelBase
{
    private const string CheckText = "Check for updates";
    private const string LookingMessage = "Looking for updates…";
    private const string UpToDateMessage = "You have the newest version.";
    private const string NoReleaseMessage = "No published version was found.";
    private const string NoInternetMessage = "There is no internet connection.";
    private const string CheckFailedMessage = "It did not work. Try again later.";
    private const string StopMessage = "Press Stop first, then try again.";
    private const string DownloadFailedMessage = "The download did not work. Try again.";
    private const string SetupFailedMessage = "The installer could not be started.";

    private readonly IAppUpdater _updater;
    private readonly Func<bool> _isSessionRunning;
    private readonly Action<string> _startSetup;
    private readonly Action _closeApp;
    private readonly RelayCommand _actionCommand;
    private AppUpdate? _update;
    private string _actionText = CheckText;
    private string _message = string.Empty;
    private bool _isBusy;

    public AppUpdateViewModel(
        IAppUpdater updater,
        Version current,
        Func<bool> isSessionRunning,
        Action<string> startSetup,
        Action closeApp)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(isSessionRunning);
        ArgumentNullException.ThrowIfNull(startSetup);
        ArgumentNullException.ThrowIfNull(closeApp);
        _updater = updater;
        _isSessionRunning = isSessionRunning;
        _startSetup = startSetup;
        _closeApp = closeApp;
        Title = $"Green Caption Studio {VersionText(current)}";
        _actionCommand = new RelayCommand(
            () => _ = _update is null ? CheckAsync() : UpdateAsync(),
            () => !IsBusy);
        ActionCommand = _actionCommand;
    }

    public string Title { get; }

    public string ActionText
    {
        get => _actionText;
        private set => SetProperty(ref _actionText, value);
    }

    public ICommand ActionCommand { get; }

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
                _actionCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Checks for a published update without letting failures escape.</summary>
    public async Task CheckAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        Message = LookingMessage;
        try
        {
            UpdateCheck check = await _updater.CheckAsync(CancellationToken.None);
            if (check.Result == UpdateCheckResult.Available && check.Update is { } update)
            {
                _update = update;
                ActionText = $"Update to {VersionText(update.Version)}";
                Message = $"Version {VersionText(update.Version)} is available.";
            }
            else
            {
                _update = null;
                ActionText = CheckText;
                Message = check.Result switch
                {
                    UpdateCheckResult.UpToDate => UpToDateMessage,
                    UpdateCheckResult.NoRelease => NoReleaseMessage,
                    UpdateCheckResult.NoInternet => NoInternetMessage,
                    _ => CheckFailedMessage,
                };
            }
        }
        catch
        {
            _update = null;
            ActionText = CheckText;
            Message = CheckFailedMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Downloads the available setup and starts it when no session is running.</summary>
    public async Task UpdateAsync()
    {
        if (IsBusy || _update is not { } update)
        {
            return;
        }

        try
        {
            if (_isSessionRunning())
            {
                Message = StopMessage;
                return;
            }
        }
        catch
        {
            Message = DownloadFailedMessage;
            return;
        }

        IsBusy = true;
        Message = $"Downloading version {VersionText(update.Version)}…";
        try
        {
            string? path;
            try
            {
                path = await _updater.DownloadAsync(update, CancellationToken.None);
            }
            catch
            {
                path = null;
            }

            if (path is null)
            {
                Message = DownloadFailedMessage;
                return;
            }

            if (_isSessionRunning())
            {
                Message = StopMessage;
                return;
            }

            try
            {
                _startSetup(path);
            }
            catch
            {
                Message = SetupFailedMessage;
                return;
            }

            _closeApp();
        }
        catch
        {
            Message = DownloadFailedMessage;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string VersionText(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
}
