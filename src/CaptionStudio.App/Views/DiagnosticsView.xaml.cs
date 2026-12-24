using System.Windows.Controls;

namespace CaptionStudio.App.Views;

/// <summary>
/// Diagnostics view: logs, service/model connection status and error surfaces.
/// All behavior lives in <see cref="ViewModels.DiagnosticsViewModel"/>.
/// </summary>
public partial class DiagnosticsView : UserControl
{
    public DiagnosticsView()
    {
        InitializeComponent();
    }
}