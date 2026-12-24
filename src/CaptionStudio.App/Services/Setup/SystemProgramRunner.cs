using System.Diagnostics;
using System.IO;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Setup;

/// <summary>Runs programs and opens addresses through the Windows shell.</summary>
public sealed class SystemProgramRunner : IProgramRunner
{
    /// <inheritdoc/>
    public async Task<int> RunAsync(
        string path,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(arguments);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("The executable path must be fully qualified.", nameof(path));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The process could not be started.");
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    /// <inheritdoc/>
    public void Open(string address)
    {
        if (address is null
            || (!address.StartsWith("https://", StringComparison.Ordinal)
                && !address.StartsWith("ms-settings:", StringComparison.Ordinal)))
        {
            throw new ArgumentException("Only HTTPS and ms-settings addresses can be opened.", nameof(address));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = address,
            UseShellExecute = true,
        };
        // Windows can return null when an existing program opens the address.
        using Process? process = Process.Start(startInfo);
    }
}
