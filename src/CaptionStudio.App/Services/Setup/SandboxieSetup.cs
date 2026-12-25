using System.IO;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Setup;

/// <summary>
/// Creates the app's own sandbox with Sandboxie-Plus's own tools. This class may only
/// ever pass its own <see cref="BoxName"/>: no other box, no GlobalSettings, and no direct
/// writing of Sandboxie.ini.
/// </summary>
public sealed class SandboxieSetup : ISandboxSetup
{
    public const string BoxName = "GreenCaptionStudio";

    private static readonly TimeSpan ProgramTimeout = TimeSpan.FromSeconds(20);
    private static readonly string[] Templates =
        ["LingerPrograms", "BlockPorts", "qWave", "FileCopy", "SkipHook", "OpenBluetooth"];

    private readonly IEnvironmentDiscovery _discovery;
    private readonly IProgramRunner _runner;
    private readonly IFileSystemReader _files;
    private readonly TimeSpan _retryDelay;

    public SandboxieSetup(
        IEnvironmentDiscovery discovery,
        IProgramRunner runner,
        IFileSystemReader files,
        TimeSpan? retryDelay = null)
    {
        _discovery = discovery;
        _runner = runner;
        _files = files;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(1);
    }

    /// <inheritdoc/>
    public async Task<SandboxSetupResult> EnsureAsync(CancellationToken cancellationToken)
    {
        try
        {
            EnvironmentReport report = await DiscoverAsync(cancellationToken);
            if (!report.SandboxiePlus.IsFound || string.IsNullOrWhiteSpace(report.SandboxiePlus.Path))
            {
                return SandboxSetupResult.SandboxieMissing;
            }

            string? folder = Path.GetDirectoryName(report.SandboxiePlus.Path);
            if (string.IsNullOrWhiteSpace(folder))
            {
                return SandboxSetupResult.SandboxieMissing;
            }

            string sbieIniPath = Path.Combine(folder, "SbieIni.exe");
            string startPath = Path.Combine(folder, "Start.exe");
            if (!_files.FileExists(sbieIniPath) || !_files.FileExists(startPath))
            {
                return SandboxSetupResult.SandboxieMissing;
            }

            if (HasBox(report))
            {
                return SandboxSetupResult.Ready;
            }

            string[][] commands =
            [
                ["set", BoxName, "Enabled", "y"],
                ["set", BoxName, "ConfigLevel", "10"],
                ["set", BoxName, "BlockNetworkFiles", "y"],
                ["set", BoxName, "UseFileDeleteV2", "y"],
                ["set", BoxName, "Template", "AutoRecoverIgnore"],
            ];

            foreach (string[] arguments in commands)
            {
                await RunAsync(sbieIniPath, arguments, cancellationToken);
            }

            foreach (string template in Templates)
            {
                await RunAsync(
                    sbieIniPath,
                    ["append", BoxName, "Template", template],
                    cancellationToken);
            }

            await RunAsync(startPath, ["/reload"], cancellationToken);

            for (int attempt = 0; attempt < 5; attempt++)
            {
                report = await DiscoverAsync(cancellationToken);
                if (HasBox(report))
                {
                    return SandboxSetupResult.Ready;
                }

                if (attempt < 4)
                {
                    await Task.Delay(_retryDelay, cancellationToken);
                }
            }

            return SandboxSetupResult.Failed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return SandboxSetupResult.Failed;
        }
    }

    private async Task<EnvironmentReport> DiscoverAsync(CancellationToken cancellationToken)
    {
        EnvironmentReport report = await Task.Run(_discovery.Discover, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return report;
    }

    private async Task<int> RunAsync(
        string path,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProgramTimeout);
        int exitCode = await _runner.RunAsync(path, arguments, timeout.Token);
        cancellationToken.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested)
        {
            throw new TimeoutException("The Sandboxie-Plus tool did not finish in time.");
        }

        return exitCode;
    }

    private static bool HasBox(EnvironmentReport report) =>
        report.Sandboxes.Names.Any(name => string.Equals(name, BoxName, StringComparison.OrdinalIgnoreCase));
}
