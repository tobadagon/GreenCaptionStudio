using System.Windows;

namespace CaptionStudio.App.Views;

/// <summary>Remembers the window bounds of the full and captions-only views.</summary>
public sealed class ViewPlacement
{
    private Rect? _fullView;
    private Rect? _captionsOnly;

    public void Restore(Rect? fullView, Rect? captionsOnly)
    {
        _fullView = fullView;
        _captionsOnly = captionsOnly;
    }

    public Rect? Switch(bool toCaptionsOnly, Rect current)
    {
        if (toCaptionsOnly)
        {
            if (!current.IsEmpty)
                _fullView = current;
            return _captionsOnly;
        }

        if (!current.IsEmpty)
            _captionsOnly = current;
        return _fullView;
    }
}
