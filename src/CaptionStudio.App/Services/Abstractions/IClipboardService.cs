namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Writes text to the system clipboard when the user clicks a copy button.
/// The app only ever writes; it never reads the clipboard, so no text from
/// another program ever enters the app.
/// </summary>
public interface IClipboardService
{
    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard. Returns false when the
    /// text is blank or the clipboard could not be set (another program holds
    /// it); the previous clipboard content then stays untouched.
    /// </summary>
    bool TrySetText(string text);
}