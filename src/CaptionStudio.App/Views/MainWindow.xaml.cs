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
    private LiveSessionViewModel? _liveSession;
    private Rect? _fullViewBounds;
    private Rect? _captionsOnlyBounds;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += OnSizeChanged;
        LocationChanged += OnLocationChanged;
        SubscribeToLiveSession();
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

    private Rect CurrentBounds => new(Left, Top, ActualWidth, ActualHeight);

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => RememberBounds();

    private void OnLocationChanged(object? sender, EventArgs e) => RememberBounds();

    private void RememberBounds()
    {
        if (WindowState is WindowState.Maximized or WindowState.Minimized)
            return;
        if (_liveSession?.IsCaptionsOnly == true)
            _captionsOnlyBounds = CurrentBounds;
        else
            _fullViewBounds = CurrentBounds;
    }
}
