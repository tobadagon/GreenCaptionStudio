using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CaptionStudio.App.ViewModels;

namespace CaptionStudio.App.Views;

/// <summary>
/// One translation direction's settings card, bound to a
/// <see cref="TranslationSettingsViewModel"/>.
///
/// The PasswordBox cannot bind its password, so it is the only input wired
/// in code-behind: every typed character is written to
/// <see cref="TranslationSettingsViewModel.NewApiKey"/>, and the box is kept
/// in sync with that property in both directions (see <see cref="SyncPasswordBox"/>).
/// Navigating away recreates the page while the view model survives with the
/// typed key: without the sync the new empty box would hide a key the view
/// model still holds, and an invisible key could be saved. A PasswordBox shows
/// dots only, so syncing never makes a key readable. The stored key is never
/// shown.
/// </summary>
public partial class TranslationSettingsControl : UserControl
{
    private TranslationSettingsViewModel? _viewModel;

    public TranslationSettingsControl()
    {
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();
        _viewModel = e.NewValue as TranslationSettingsViewModel;
        Attach();

        // The box must show exactly what the view model holds — including a key
        // typed on an earlier visit, which survives because only the page is
        // recreated.
        SyncPasswordBox();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Detach first: the DataContext may already have subscribed while
        // the control was being placed, and a double subscription would run
        // every handler twice.
        Detach();
        Attach();
        SyncPasswordBox();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    private void Attach()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void Detach()
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }
    }

    /// <summary>
    /// Writes the view model's key into the box, but only when the two differ.
    ///
    /// The comparison stops a loop: setting the box fires PasswordChanged,
    /// which writes the same value back into the view model, which would raise
    /// NewApiKey again. A PasswordBox shows dots only, so nothing becomes
    /// readable.
    /// </summary>
    private void SyncPasswordBox()
    {
        var typed = _viewModel?.NewApiKey ?? string.Empty;
        if (ApiKeyBox.Password != typed)
        {
            ApiKeyBox.Password = typed;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TranslationSettingsViewModel.NewApiKey))
        {
            return;
        }

        // After a successful save the view model clears the typed key; the box
        // must not keep showing it.
        SyncPasswordBox();
    }

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.NewApiKey = ApiKeyBox.Password;
        }
    }
}

/// <summary>
/// Negates a boolean, so the inputs can bind
/// IsEnabled="{Binding IsBusy, Converter=...}" and stay enabled while the
/// view model is idle.
/// </summary>
public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is false;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is false;
}