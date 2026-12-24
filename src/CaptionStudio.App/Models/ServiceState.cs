namespace CaptionStudio.App.Models;

/// <summary>Lifecycle state of a caption or translation service.</summary>
public enum ServiceState
{
    /// <summary>No connection to the underlying service; nothing is running.</summary>
    Disconnected,

    /// <summary>A start sequence is in progress.</summary>
    Starting,

    /// <summary>The service is running and delivering output.</summary>
    Running,

    /// <summary>A stop sequence is in progress.</summary>
    Stopping,

    /// <summary>The service failed; details belong in diagnostics.</summary>
    Error,
}