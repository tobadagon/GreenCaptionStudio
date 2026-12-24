namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Changes the visibility of one Live Captions engine window.</summary>
public interface IEngineWindowControl
{
    /// <summary>
    /// Hides or shows the caption window belonging to <paramref name="processId"/>.
    /// </summary>
    /// <returns>
    /// False when that process has no caption window or the change failed;
    /// otherwise true. Implementations do not throw for a failed change.
    /// </returns>
    bool SetHidden(int processId, bool hidden);
}
