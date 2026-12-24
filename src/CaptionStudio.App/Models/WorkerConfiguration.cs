namespace CaptionStudio.App.Models;

/// <summary>
/// Complete, self-contained configuration for one translation worker.
///
/// Each worker owns its own configuration file, working directory and history
/// database. The English → Spanish and Spanish → English workers must never
/// share state: they run as independent instances (one normally, one inside a
/// separate, user-configured Sandboxie-Plus sandbox) and must be configurable
/// separately.
/// </summary>
public sealed class WorkerConfiguration
{
    /// <summary>Stable identifier, e.g. "en-es" or "es-en".</summary>
    public required string Id { get; init; }

    /// <summary>Human-readable name shown in the UI.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Translation direction this worker is responsible for.</summary>
    public TranslationDirection Direction { get; init; }

    /// <summary>How the worker process is launched (normal desktop or Sandboxie-Plus).</summary>
    public LaunchProfile LaunchProfile { get; init; } = LaunchProfile.Normal;

    /// <summary>
    /// Sandboxie-Plus sandbox name, chosen by the user. Null means "not chosen
    /// yet"; there is no default sandbox name. Only meaningful when
    /// <see cref="LaunchProfile"/> is <see cref="LaunchProfile.Sandboxed"/> —
    /// a sandboxed worker cannot start until it is set.
    /// </summary>
    public string? SandboxName { get; set; }

    /// <summary>
    /// This worker's translation settings (endpoint, model, prompt, sampling).
    /// API keys are never part of this configuration; they live in the
    /// encrypted secret store only.
    /// </summary>
    public TranslationSettings Translation { get; init; } = new();

    /// <summary>
    /// Path to the worker executable. Assigned during the integration phase;
    /// the foundation never assumes a value.
    /// </summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Worker-specific working directory. Never shared with other workers.</summary>
    public string WorkingDirectory { get; init; } = string.Empty;

    /// <summary>Worker-specific history database file. Never shared with other workers.</summary>
    public string HistoryDatabasePath { get; init; } = string.Empty;

    /// <summary>Worker-specific configuration file. Never shared with other workers.</summary>
    public string ConfigurationPath { get; init; } = string.Empty;
}