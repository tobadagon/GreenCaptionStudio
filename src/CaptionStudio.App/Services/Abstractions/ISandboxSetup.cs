namespace CaptionStudio.App.Services.Abstractions;

/// <summary>The outcome of ensuring the application's sandbox exists.</summary>
public enum SandboxSetupResult
{
    Ready,
    SandboxieMissing,
    Failed
}

/// <summary>Creates and verifies the application's own sandbox.</summary>
public interface ISandboxSetup
{
    /// <summary>Ensures that <c>GreenCaptionStudio</c> exists and is readable.</summary>
    Task<SandboxSetupResult> EnsureAsync(CancellationToken cancellationToken);
}
