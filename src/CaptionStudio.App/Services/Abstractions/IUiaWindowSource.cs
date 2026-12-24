namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Finds the Live Captions window through UI Automation.
///
/// Read-only: searching sends no input to any window and never starts,
/// activates, moves or stops anything.
/// </summary>
public interface IUiaWindowSource
{
    /// <summary>
    /// Finds the caption window, optionally restricted to one process.
    /// </summary>
    /// <param name="processId">
    /// The process that must own the window, or null to accept the first
    /// caption window of any process.
    /// </param>
    /// <returns>
    /// The window to read, or null when no such window exists now.
    /// </returns>
    ICaptionWindow? FindCaptionWindow(int? processId);
}

/// <summary>
/// One found Live Captions window.
///
/// Read-only: reading the caption sends no input to the window and never
/// changes it.
/// </summary>
public interface ICaptionWindow
{
    /// <summary>
    /// Reads the caption the window shows right now.
    /// </summary>
    /// <returns>The read outcome; the window itself is never modified.</returns>
    CaptionReadResult ReadCaption();
}

/// <summary>The outcome of one caption read.</summary>
public enum CaptionReadStatus
{
    /// <summary>The caption element was found and its text was read.</summary>
    Text,

    /// <summary>The window is alive, but it shows no caption element right now.</summary>
    NoCaptionElement,

    /// <summary>The window closed or became unreadable while being read.</summary>
    WindowGone,
}

/// <summary>
/// The result of one <see cref="ICaptionWindow.ReadCaption"/> call.
/// </summary>
/// <param name="Status">What the read found.</param>
/// <param name="Text">
/// The caption text when <see cref="CaptionReadStatus.Text"/>; null for every
/// other status.
/// </param>
public sealed record CaptionReadResult(CaptionReadStatus Status, string? Text);