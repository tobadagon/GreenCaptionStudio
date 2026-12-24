using System.Windows.Automation;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// Finds the Live Captions window with UI Automation and reads the caption
/// text it shows. This is the only file that uses <c>System.Windows.Automation</c>.
///
/// Read-only: searching and reading send no input to any window, and nothing
/// here starts, activates, moves or stops anything. No control pattern is
/// used and there is no P/Invoke.
///
/// Two caveats. First, the two identifiers searched for — the window class
/// name <c>LiveCaptionsDesktopWindow</c> and the caption element's
/// automation id <c>CaptionsTextBlock</c> — are undocumented: they are not
/// a stable contract, and a Windows update can change or remove them, which
/// breaks this reader. Second, the window's "Ready to show live captions"
/// screen (its idle state) must not be relied on: that screen and its
/// <c>ReadyToCaptionTextBlock</c> element are not a caption, and nothing
/// here treats them as one or as a signal that captions are working.
/// </summary>
public sealed class UiaWindowSource : IUiaWindowSource
{
    private const string CaptionWindowClassName = "LiveCaptionsDesktopWindow";
    private const string CaptionTextAutomationId = "CaptionsTextBlock";

    /// <inheritdoc/>
    public ICaptionWindow? FindCaptionWindow(int? processId)
    {
        // Only the direct children of the root can be a caption window.
        Condition condition = new PropertyCondition(AutomationElement.ClassNameProperty, CaptionWindowClassName);
        if (processId is int pid)
        {
            condition = new AndCondition(condition, new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
        }

        AutomationElement? window = AutomationElement.RootElement.FindFirst(TreeScope.Children, condition);
        return window is null ? null : new UiaCaptionWindow(window);
    }

    /// <summary>
    /// One caption window found by <see cref="UiaWindowSource"/>, read
    /// through UI Automation.
    /// </summary>
    private sealed class UiaCaptionWindow(AutomationElement window) : ICaptionWindow
    {
        /// <inheritdoc/>
        public CaptionReadResult ReadCaption()
        {
            AutomationElement? caption;
            try
            {
                caption = window.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, CaptionTextAutomationId));
            }
            catch (ElementNotAvailableException)
            {
                // The window closed while being searched: report it as gone.
                return new CaptionReadResult(CaptionReadStatus.WindowGone, null);
            }

            if (caption is null)
            {
                // No caption element. Confirm the window itself is still
                // alive, so a closed window is reported as gone instead of
                // as a missing element.
                try
                {
                    _ = window.Current.ProcessId;
                }
                catch (ElementNotAvailableException)
                {
                    return new CaptionReadResult(CaptionReadStatus.WindowGone, null);
                }

                return new CaptionReadResult(CaptionReadStatus.NoCaptionElement, null);
            }

            try
            {
                return new CaptionReadResult(CaptionReadStatus.Text, caption.Current.Name ?? string.Empty);
            }
            catch (ElementNotAvailableException)
            {
                // The window closed while the text was being read.
                return new CaptionReadResult(CaptionReadStatus.WindowGone, null);
            }
        }
    }
}