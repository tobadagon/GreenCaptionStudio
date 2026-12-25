using System.Windows.Input;
using CaptionStudio.App.Commands;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.ViewModels;

/// <summary>
/// View model for the Sandboxie-Plus sandbox used by one sandboxed worker.
/// The selected name is an editable copy: it changes the worker only when
/// <see cref="SaveAsync"/> succeeds. Constructing this view model does not
/// discover anything or read or write the configuration store.
/// </summary>
public sealed class SandboxSettingsViewModel : ViewModelBase
{
    private const string CheckingMessage = "Checking…";
    private const string CreateSandboxMessage = "There is no sandbox yet. Open Sandboxie-Plus, choose Sandbox, then Create New Box, then press Look again here.";
    private const string ChooseSandboxMessage = "Choose a sandbox.";
    private const string SavedMessage = "Saved.";
    private const string SaveFailedMessage = "The settings could not be saved.";
    private const string DiscoveryFailedMessage = "The environment check could not be completed.";

    private readonly AppConfig _config;
    private readonly WorkerConfiguration _worker;
    private readonly IConfigStore _configStore;
    private readonly IEnvironmentDiscovery _discovery;
    private readonly RelayCommand _refreshCommand;
    private readonly RelayCommand _saveCommand;

    private EnvironmentReport? _report;
    private bool _discoveryFailed;
    private IReadOnlyList<string> _names = [];
    private IReadOnlyList<string> _discoveredNames = [];
    private IReadOnlyList<string> _displayNames = [];
    private string? _selectedName;
    private string _message = CheckingMessage;
    private bool _isRefreshing;
    private bool _isSaving;

    public SandboxSettingsViewModel(
        AppConfig config,
        WorkerConfiguration worker,
        IConfigStore configStore,
        IEnvironmentDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(discovery);

        _config = config;
        _worker = worker;
        _configStore = configStore;
        _discovery = discovery;
        _selectedName = worker.SandboxName;

        _refreshCommand = new RelayCommand(
            () => _ = RefreshAsync(),
            () => !IsRefreshing && !IsSaving);
        _saveCommand = new RelayCommand(() => _ = SaveAsync(), CanSave);
        RefreshCommand = _refreshCommand;
        SaveCommand = _saveCommand;

        // Keep a saved name visible while the first check is running. It is
        // not treated as a discovered sandbox and cannot be saved by itself.
        UpdateDisplayNames();
    }

    /// <summary>The sandbox names returned by the latest discovery.</summary>
    public IReadOnlyList<string> Names
    {
        get => _names;
        private set => SetProperty(ref _names, value);
    }

    /// <summary>
    /// Names shown by the ComboBox. A selected name missing from discovery is
    /// included here only so the user can still see it; <see cref="Names"/>
    /// remains the actual discovered list used to validate Save.
    /// </summary>
    public IReadOnlyList<string> DisplayNames
    {
        get => _displayNames;
        private set => SetProperty(ref _displayNames, value);
    }

    /// <summary>The chosen sandbox name, or null when nothing is chosen.</summary>
    public string? SelectedName
    {
        get => _selectedName;
        set
        {
            if (SetProperty(ref _selectedName, value))
            {
                if (!IsSaving)
                {
                    RefreshMessage();
                }

                _saveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The sandbox name currently saved for the worker.</summary>
    public string? SavedName => _worker.SandboxName;

    /// <summary>Status or explanation text for the sandbox settings.</summary>
    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value ?? string.Empty);
    }

    /// <summary>Whether environment discovery is running.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                _refreshCommand.RaiseCanExecuteChanged();
                _saveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Whether the configuration is being saved.</summary>
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                _refreshCommand.RaiseCanExecuteChanged();
                _saveCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Whether discovery or saving is currently running.</summary>
    public bool IsBusy => IsRefreshing || IsSaving;

    /// <summary>"Look again": runs discovery again; disabled while busy.</summary>
    public ICommand RefreshCommand { get; }

    /// <summary>Saves a changed name that is in the discovered list.</summary>
    public ICommand SaveCommand { get; }

    /// <summary>
    /// Runs discovery off the calling thread and never lets an exception
    /// escape. A call arriving while another refresh is running is ignored.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (IsRefreshing || IsSaving)
        {
            return;
        }

        IsRefreshing = true;
        _report = null;
        _discoveryFailed = false;
        Message = CheckingMessage;

        try
        {
            EnvironmentReport report = await Task.Run(_discovery.Discover);
            ApplyReport(report);
        }
        catch
        {
            ApplyDiscoveryFailure();
        }
        finally
        {
            IsRefreshing = false;
            _saveCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// Saves the selected name when it differs from the worker's saved name
    /// and is in the discovered list. A failed save restores the old worker
    /// value while leaving the user's selection visible.
    /// </summary>
    public async Task SaveAsync()
    {
        if (!CanSave())
        {
            return;
        }

        IsSaving = true;
        Message = string.Empty;
        var oldName = _worker.SandboxName;
        var newName = SelectedName!;

        try
        {
            _worker.SandboxName = newName;
            await _configStore.SaveAsync(_config);
            Message = SavedMessage;
        }
        catch
        {
            _worker.SandboxName = oldName;
            Message = SaveFailedMessage;
        }
        finally
        {
            IsSaving = false;
            _saveCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Saves and selects a sandbox without requiring an earlier discovery.</summary>
    public async Task<bool> UseAsync(string name)
    {
        if (IsSaving)
        {
            return false;
        }

        IsSaving = true;
        Message = string.Empty;
        string? oldName = _worker.SandboxName;
        try
        {
            _worker.SandboxName = name;
            UpdateDisplayNames();
            await _configStore.SaveAsync(_config);
            SelectedName = name;
        }
        catch
        {
            _worker.SandboxName = oldName;
            SelectedName = oldName;
            Message = SaveFailedMessage;
            return false;
        }
        finally
        {
            IsSaving = false;
            _saveCommand.RaiseCanExecuteChanged();
        }

        await RefreshAsync();
        return true;
    }

    private bool CanSave() =>
        !IsRefreshing
        && !IsSaving
        && _report is not null
        && _report.SandboxiePlus.IsFound
        && _report.Sandboxes.IsReadable
        && SelectedName is { } name
        && !string.IsNullOrWhiteSpace(name)
        && _discoveredNames.Contains(name)
        && name != _worker.SandboxName;

    private void ApplyReport(EnvironmentReport report)
    {
        _report = report;
        _discoveryFailed = false;
        _discoveredNames = report.Sandboxes.Names.ToArray();
        Names = _discoveredNames;
        UpdateDisplayNames();
        RefreshMessage();
        _saveCommand.RaiseCanExecuteChanged();
    }

    private void ApplyDiscoveryFailure()
    {
        _report = null;
        _discoveryFailed = true;
        _discoveredNames = [];
        Names = [];
        UpdateDisplayNames();
        Message = DiscoveryFailedMessage;
        _saveCommand.RaiseCanExecuteChanged();
    }

    private void UpdateDisplayNames()
    {
        var displayNames = new List<string>(_discoveredNames);
        AddDisplayName(displayNames, _worker.SandboxName);
        AddDisplayName(displayNames, SelectedName);

        if (!displayNames.SequenceEqual(_displayNames))
        {
            DisplayNames = displayNames;
        }
    }

    private static void AddDisplayName(List<string> displayNames, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && !displayNames.Contains(name))
        {
            displayNames.Add(name);
        }
    }

    private void RefreshMessage()
    {
        if (_discoveryFailed)
        {
            Message = DiscoveryFailedMessage;
            return;
        }

        if (_report is null)
        {
            Message = CheckingMessage;
            return;
        }

        if (!_report.SandboxiePlus.IsFound)
        {
            Message = _report.SandboxiePlus.Detail;
            return;
        }

        if (!_report.Sandboxes.IsReadable)
        {
            Message = _report.Sandboxes.Detail;
            return;
        }

        var selected = SelectedName;
        if (!string.IsNullOrWhiteSpace(selected) && !_discoveredNames.Contains(selected))
        {
            Message = $"The sandbox {selected} was not found.";
            return;
        }

        if (_discoveredNames.Count == 0)
        {
            Message = CreateSandboxMessage;
            return;
        }

        Message = string.IsNullOrWhiteSpace(selected) ? ChooseSandboxMessage : string.Empty;
    }
}
