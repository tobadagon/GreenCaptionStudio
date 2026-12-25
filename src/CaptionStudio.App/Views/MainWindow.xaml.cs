#nullable enable
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using CaptionStudio.App.ViewModels;

namespace CaptionStudio.App.Views;

/// <summary>
/// Application shell: toolbar, sidebar navigation and content host.
/// All behavior lives in <see cref="ViewModels.MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ViewPlacement _placement = new();
    private readonly WindowPlacementStore? _placementStore;
    private LiveSessionViewModel? _liveSession;
    private Rect? _fullViewBounds;
    private Rect? _captionsOnlyBounds;
    private bool _restoringPlacement;

    public MainWindow(WindowPlacementStore? placementStore = null)
    {
        _placementStore = placementStore;
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
        LocationChanged += OnLocationChanged;
        SubscribeToLiveSession();

        var saved = placementStore?.Load();
        if (saved is null)
            return;

        var screens = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var fullView = WindowPlacementStore.Fit(saved.FullView, new Size(1080, 640), screens);
        var captionsOnly = WindowPlacementStore.Fit(saved.CaptionsOnly, new Size(360, 200), screens);
        _restoringPlacement = true;
        Loaded += (_, _) => _restoringPlacement = false;
        _placement.Restore(fullView, captionsOnly);
        _fullViewBounds = fullView;
        _captionsOnlyBounds = captionsOnly;

        if (fullView is not { } bounds)
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        if (saved.IsMaximized)
            WindowState = WindowState.Maximized;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        SubscribeToLiveSession();

    private void SubscribeToLiveSession()
    {
        if (_liveSession is not null)
            _liveSession.PropertyChanged -= OnLiveSessionPropertyChanged;
        _liveSession = (DataContext as MainViewModel)?.LiveSession;
        if (_liveSession is not null)
            _liveSession.PropertyChanged += OnLiveSessionPropertyChanged;
    }

    private void OnLiveSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LiveSessionViewModel.IsCaptionsOnly) ||
            _liveSession is null ||
            WindowState is WindowState.Maximized or WindowState.Minimized)
            return;

        var toCaptionsOnly = _liveSession.IsCaptionsOnly;
        var current = toCaptionsOnly
            ? _fullViewBounds ?? CurrentBounds
            : _captionsOnlyBounds ?? CurrentBounds;
        var destination = _placement.Switch(toCaptionsOnly, current);
        if (destination is null)
            return;

        var bounds = destination.Value;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            if (_liveSession?.IsCaptionsOnly != toCaptionsOnly ||
                WindowState is WindowState.Maximized or WindowState.Minimized)
                return;

            Left = bounds.Left;
            Top = bounds.Top;
            Width = bounds.Width;
            Height = bounds.Height;
        }));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _placementStore is null)
            return;

        _placementStore.Save(new SavedPlacement(
            ToSavedWindow(_fullViewBounds),
            ToSavedWindow(_captionsOnlyBounds),
            WindowState == WindowState.Maximized && _liveSession?.IsCaptionsOnly != true));
    }

    private static SavedWindow? ToSavedWindow(Rect? bounds) =>
        bounds is { } value
            ? new SavedWindow(value.Left, value.Top, value.Width, value.Height)
            : null;

    private Rect CurrentBounds => new(Left, Top, ActualWidth, ActualHeight);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => RememberBounds();

    private void OnLocationChanged(object? sender, EventArgs e) => RememberBounds();

    private void RememberBounds()
    {
        if (_restoringPlacement)
            return;
        if (WindowState is WindowState.Maximized or WindowState.Minimized)
            return;
        if (_liveSession?.IsCaptionsOnly == true)
            _captionsOnlyBounds = CurrentBounds;
        else
            _fullViewBounds = CurrentBounds;
    }
}
