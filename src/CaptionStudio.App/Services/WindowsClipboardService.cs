using System.Runtime.InteropServices;
using System.Windows;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services;

/// <summary>
/// The real clipboard: writes text with
/// <see cref="Clipboard.SetDataObject(string, bool)"/>. Another program can
/// hold the clipboard open; that shows up as an <see cref="ExternalException"/>,
/// which is caught and reported as false. There are no sleeps and no own
/// retry loop, and the text is never logged.
/// </summary>
public sealed class WindowsClipboardService : IClipboardService
{
    /// <inheritdoc/>
    public bool TrySetText(string text)
    {
        // Blank text is refused here so the clipboard keeps its content.
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            Clipboard.SetDataObject(text, true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}