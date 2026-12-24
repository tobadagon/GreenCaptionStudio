using System.Windows.Controls;

namespace CaptionStudio.App.Views;

/// <summary>
/// Live Session dashboard hosting the three service panels.
/// All behavior lives in <see cref="ViewModels.LiveSessionViewModel"/>.
/// </summary>
public partial class LiveSessionView : UserControl
{
    public LiveSessionView()
    {
        InitializeComponent();
    }
}