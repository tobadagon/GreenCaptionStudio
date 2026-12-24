using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Captions;

/// <summary>What <see cref="CaptionPoller"/> holds after its last poll.</summary>
public enum CaptionPollerStatus
{
    /// <summary>
    /// No caption window is held; the next poll searches for one.
    /// </summary>
    NoWindow,

    /// <summary>
    /// A window is held, but its caption element is missing right now.
    /// </summary>
    NoCaptionElement,

    /// <summary>
    /// A window is held and its caption text was read.
    /// </summary>
    Reading,
}

/// <summary>
/// Turns raw caption reads into snapshots: it holds the caption window,
/// reads it and returns a snapshot only when the visible text differs from
/// the last text that was returned.
///
/// This is pure logic: no timers, no threads and no UI Automation here. The
/// caller decides when to poll (see <see cref="LiveCaptionsSource"/>) and
/// <see cref="Poll"/> must be called from one thread at a time.
/// </summary>
public sealed class CaptionPoller
{
    private readonly string _workerId;
    private readonly IUiaWindowSource _windows;
    private readonly TimeProvider _time;
    private readonly int? _processId;

    private ICaptionWindow? _window;
    private string? _lastReturnedText;
    private bool _returnedAnySnapshot;

    /// <summary>
    /// Creates a poller for one caption worker.
    /// </summary>
    /// <param name="workerId">The worker whose snapshots this poller produces.</param>
    /// <param name="windows">The UI Automation window source to search.</param>
    /// <param name="time">The clock that timestamps every snapshot.</param>
    /// <param name="processId">
    /// Restricts the window search to this process, or null to accept the
    /// first caption window of any process.
    /// </param>
    public CaptionPoller(string workerId, IUiaWindowSource windows, TimeProvider time, int? processId = null)
    {
        _workerId = workerId;
        _windows = windows;
        _time = time;
        _processId = processId;
    }

    /// <summary>
    /// What the poller holds after its last poll. Starts as
    /// <see cref="CaptionPollerStatus.NoWindow"/>.
    /// </summary>
    public CaptionPollerStatus Status { get; private set; } = CaptionPollerStatus.NoWindow;

    /// <summary>
    /// Finds the window when there is none, reads it and returns a snapshot
    /// only when the text differs from the last text that was returned.
    /// </summary>
    /// <returns>
    /// The new snapshot, or null when there is nothing new to report: no
    /// window, no caption element, or text that did not change.
    /// </returns>
    /// <remarks>
    /// The first empty text gives no snapshot, but a change from text to
    /// empty does. <see cref="CaptionReadStatus.WindowGone"/> drops the
    /// window so the next poll searches again; text that is the same after
    /// the window comes back gives no snapshot.
    ///
    /// When the search or the read throws — UI Automation can throw
    /// <c>COMException</c> and others, not only
    /// <c>ElementNotAvailableException</c> — the poller drops the window,
    /// sets the status to <see cref="CaptionPollerStatus.NoWindow"/> and
    /// rethrows, so the caller can record the error; the next poll searches
    /// again.
    /// </remarks>
    public CaptionSnapshot? Poll()
    {
        try
        {
            _window ??= _windows.FindCaptionWindow(_processId);
            if (_window is null)
            {
                Status = CaptionPollerStatus.NoWindow;
                return null;
            }

            CaptionReadResult result = _window.ReadCaption();
            switch (result.Status)
            {
                case CaptionReadStatus.WindowGone:
                    // Drop the window so the next poll searches for a new one.
                    _window = null;
                    Status = CaptionPollerStatus.NoWindow;
                    return null;

                case CaptionReadStatus.NoCaptionElement:
                    Status = CaptionPollerStatus.NoCaptionElement;
                    return null;

                default: // CaptionReadStatus.Text
                    Status = CaptionPollerStatus.Reading;
                    string text = result.Text ?? string.Empty;
                    if (_returnedAnySnapshot && string.Equals(text, _lastReturnedText, StringComparison.Ordinal))
                    {
                        // Unchanged since the last snapshot that was returned.
                        return null;
                    }

                    if (!_returnedAnySnapshot && text.Length == 0)
                    {
                        // The engine shows an empty caption for the first time:
                        // there is no caption yet, so there is no snapshot.
                        return null;
                    }

                    _returnedAnySnapshot = true;
                    _lastReturnedText = text;
                    return new CaptionSnapshot(_workerId, text, _time.GetUtcNow().UtcDateTime);
            }
        }
        catch
        {
            // The search or the read failed in a way we cannot interpret:
            // drop the window so the next poll searches again, and rethrow
            // so the caller (LiveCaptionsSource) records the error.
            _window = null;
            Status = CaptionPollerStatus.NoWindow;
            throw;
        }
    }
}