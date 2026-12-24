namespace CaptionStudio.App.Models;

/// <summary>Describes how a worker process is launched.</summary>
public enum LaunchProfile
{
    /// <summary>Launched directly on the normal Windows desktop.</summary>
    Normal,

    /// <summary>
    /// Launched inside a Sandboxie-Plus sandbox. The sandbox is chosen by the
    /// user via <see cref="WorkerConfiguration.SandboxName"/>; there is no
    /// default. A sandboxed worker cannot start until that name is set.
    /// </summary>
    Sandboxed,
}