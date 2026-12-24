namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Reports whether the current process is running inside Sandboxie.</summary>
public interface ISandboxCheck
{
    /// <summary>Whether Sandboxie has loaded into this process.</summary>
    bool IsSandboxed { get; }
}
