using System.ComponentModel;
using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for the Diagnostics view. The "This computer" card shows what
/// <see cref="IEnvironmentDiscovery"/> really found on this PC; the service row
/// follows the one shared caption session.
/// </summary>
public sealed class DiagnosticsViewModel : ViewModelBase
{
    private const string LiveCaptionsRowName = "Windows Live Captions";
    private const string SandboxiePlusRowName = "Sandboxie-Plus";
    private const string SandboxesRowName = "Sandboxes";
    private const string CheckingDetail = "Checking this computer…";
    private const string CheckFailedDetail = "The environment check could not be completed.";

    private readonly SessionViewModel _session;
    private readonly IEnvironmentDiscovery _discovery;
    private readonly RelayCommand _refreshCommand;
    private readonly ServiceStatusRow _serviceStatusRow;
    private IReadOnlyList<EnvironmentCheckItem> _environmentItems;
    private bool _isRefreshing;

    /// <param name="session">The shared caption session whose status the view lists.</param>
    /// <param name="discovery">The discovery that finds what is installed on this PC.</param>
    public DiagnosticsViewModel(SessionViewModel session, IEnvironmentDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(discovery);
        _session = session;
        _discovery = discovery;

        _serviceStatusRow = new ServiceStatusRow(
            "Live captions and translation",
            session.State,
            session.StatusText,
            session.Message);
        ServiceStatusItems = [_serviceStatusRow];
        session.PropertyChanged += OnSessionPropertyChanged;

        // The rows start as Checking; the check itself is never started here,
        // only by RefreshAsync (the "Check again" command or app startup).
        _environmentItems =
        [
            new(LiveCaptionsRowName, EnvironmentCheckState.Checking, CheckingDetail, null),
            new(SandboxiePlusRowName, EnvironmentCheckState.Checking, CheckingDetail, null),
            new(SandboxesRowName, EnvironmentCheckState.Checking, CheckingDetail, null),
        ];

        // Fire-and-forget is safe: RefreshAsync catches every failure and
        // reports it in the rows, so no exception can escape the task.
        _refreshCommand = new RelayCommand(() => _ = RefreshAsync(), () => !IsRefreshing);
        RefreshCommand = _refreshCommand;
    }

    /// <summary>The one service row, following the shared caption session.</summary>
    public IReadOnlyList<ServiceStatusRow> ServiceStatusItems { get; }

    /// <summary>
    /// The three environment check rows (Live Captions, Sandboxie-Plus and
    /// the sandbox names). Replaced as a whole after every refresh.
    /// </summary>
    public IReadOnlyList<EnvironmentCheckItem> EnvironmentItems
    {
        get => _environmentItems;
        private set => SetProperty(ref _environmentItems, value);
    }

    /// <summary>True while a discovery check is running.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                _refreshCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>"Check again": runs a new discovery check; disabled while refreshing.</summary>
    public ICommand RefreshCommand { get; }

    /// <summary>
    /// Runs the discovery check off the calling thread and sets the rows from
    /// what it really found. Never throws: when the discovery fails, every
    /// row becomes Unknown with a short plain message. A call that arrives
    /// while a check is running is ignored, so two checks never run at once.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (IsRefreshing)
        {
            return;
        }

        IsRefreshing = true;
        try
        {
            EnvironmentReport report = await Task.Run(_discovery.Discover);
            ApplyReport(report);
        }
        catch
        {
            // The discovery failed in a way it does not report itself; the
            // rows say so plainly instead of letting an exception escape.
            ApplyCheckFailed();
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Turns a discovery report into the three rows, replacing the list.</summary>
    private void ApplyReport(EnvironmentReport report)
    {
        EnvironmentItems =
        [
            ComponentToItem(LiveCaptionsRowName, report.LiveCaptions),
            ComponentToItem(SandboxiePlusRowName, report.SandboxiePlus),
            SandboxesToItem(report.Sandboxes),
        ];
    }

    private static EnvironmentCheckItem ComponentToItem(string name, ComponentInfo component) =>
        new(
            name,
            component.IsFound ? EnvironmentCheckState.Found : EnvironmentCheckState.NotFound,
            component.Detail,
            component.Path);

    /// <summary>
    /// Sandboxes are Found when at least one name was read (the detail lists
    /// the names), NotFound when the list was readable but empty and Unknown
    /// when no Sandboxie.ini could be read.
    /// </summary>
    private static EnvironmentCheckItem SandboxesToItem(SandboxList sandboxes) =>
        new(
            SandboxesRowName,
            sandboxes.Names.Count > 0
                ? EnvironmentCheckState.Found
                : sandboxes.IsReadable ? EnvironmentCheckState.NotFound : EnvironmentCheckState.Unknown,
            sandboxes.Names.Count > 0 ? string.Join(", ", sandboxes.Names) : sandboxes.Detail,
            null);

    private void ApplyCheckFailed()
    {
        EnvironmentItems =
        [
            new(LiveCaptionsRowName, EnvironmentCheckState.Unknown, CheckFailedDetail, null),
            new(SandboxiePlusRowName, EnvironmentCheckState.Unknown, CheckFailedDetail, null),
            new(SandboxesRowName, EnvironmentCheckState.Unknown, CheckFailedDetail, null),
        ];
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null
            or nameof(SessionViewModel.State)
            or nameof(SessionViewModel.StatusText))
        {
            _serviceStatusRow.State = _session.State;
            _serviceStatusRow.StatusText = _session.StatusText;
        }

        if (e.PropertyName is null or nameof(SessionViewModel.Message))
        {
            _serviceStatusRow.Detail = _session.Message;
        }
    }

    public string LogsPlaceholder => "No log entries yet — logging arrives with the service integrations.";

    public string ModelsPlaceholder => "No models configured yet.";

    public string TranslationErrorsPlaceholder => "No translation errors recorded.";

    /// <summary>One diagnostics service row, including its session detail.</summary>
    public sealed class ServiceStatusRow : ViewModelBase
    {
        private ServiceState _state;
        private string _statusText;
        private string _detail;

        internal ServiceStatusRow(string serviceName, ServiceState state, string statusText, string detail)
        {
            ServiceName = serviceName;
            _state = state;
            _statusText = statusText;
            _detail = detail;
        }

        public string ServiceName { get; }

        public ServiceState State
        {
            get => _state;
            internal set => SetProperty(ref _state, value);
        }

        public string StatusText
        {
            get => _statusText;
            internal set => SetProperty(ref _statusText, value);
        }

        public string Detail
        {
            get => _detail;
            internal set => SetProperty(ref _detail, value);
        }
    }
}
