namespace CaptionStudio.App.Services.Abstractions;

/// <summary>The outcome of a program installation operation.</summary>
public enum InstallResult
{
    Done,
    AlreadyCurrent,
    UpdateAvailable,
    Cancelled,
    RestartNeeded,
    InUse,
    NoInternet,
    Blocked,
    InstallerMissing,
    Failed
}

/// <summary>Installs, updates and checks one program.</summary>
public interface IProgramInstaller
{
    /// <summary>Installs the program identified by <paramref name="id"/>.</summary>
    Task<InstallResult> InstallAsync(string id, CancellationToken cancellationToken);

    /// <summary>Updates the program identified by <paramref name="id"/>.</summary>
    Task<InstallResult> UpdateAsync(string id, CancellationToken cancellationToken);

    /// <summary>Checks whether an update is available for <paramref name="id"/>.</summary>
    Task<InstallResult> CheckForUpdateAsync(string id, CancellationToken cancellationToken);
}
