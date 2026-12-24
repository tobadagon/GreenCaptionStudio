using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Setup;

/// <summary>Runs winget for one package and maps its exit codes.</summary>
public sealed class WingetInstaller : IProgramInstaller
{
    private readonly IProgramRunner _runner;
    private readonly IFileSystemReader _files;
    private readonly string _wingetPath;

    public WingetInstaller(IProgramRunner runner, IFileSystemReader files, string wingetPath)
    {
        _runner = runner;
        _files = files;
        _wingetPath = wingetPath;
    }

    /// <inheritdoc/>
    public Task<InstallResult> InstallAsync(string id, CancellationToken cancellationToken) =>
        RunAsync(id, cancellationToken, "install", check: false);

    /// <inheritdoc/>
    public Task<InstallResult> UpdateAsync(string id, CancellationToken cancellationToken) =>
        RunAsync(id, cancellationToken, "upgrade", check: false);

    /// <inheritdoc/>
    public Task<InstallResult> CheckForUpdateAsync(string id, CancellationToken cancellationToken) =>
        RunAsync(id, cancellationToken, "list", check: true);

    private async Task<InstallResult> RunAsync(
        string id,
        CancellationToken cancellationToken,
        string command,
        bool check)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("The package id must not be empty.", nameof(id));
        }

        if (!_files.FileExists(_wingetPath))
        {
            return InstallResult.InstallerMissing;
        }

        string[] arguments = check
            ? ["list", "--id", id, "--exact", "--upgrade-available", "--source", "winget",
                "--accept-source-agreements", "--disable-interactivity"]
            : [command, "--id", id, "--exact", "--source", "winget", "--silent",
                "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"];

        try
        {
            int exitCode = await _runner.RunAsync(_wingetPath, arguments, cancellationToken);
            return MapExitCode(exitCode, check);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return InstallResult.Failed;
        }
    }

    private static InstallResult MapExitCode(int exitCode, bool check) => exitCode switch
    {
        0 => check ? InstallResult.UpdateAvailable : InstallResult.Done,
        -1978335189 or -1978335135 or -1978334963 => InstallResult.AlreadyCurrent,
        -1978335212 => check ? InstallResult.AlreadyCurrent : InstallResult.Failed,
        -1978334964 => InstallResult.Cancelled,
        -1978334967 or -1978334966 or -1978334965 => InstallResult.RestartNeeded,
        -1978334975 or -1978334959 => InstallResult.InUse,
        -1978334969 => InstallResult.NoInternet,
        -1978335174 or -1978334961 => InstallResult.Blocked,
        _ => InstallResult.Failed,
    };
}
