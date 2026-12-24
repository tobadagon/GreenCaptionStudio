using System.Diagnostics;
using System.IO;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Processes;

/// <summary>Starts a real process without using the Windows shell.</summary>
public sealed class SystemProcessStarter : IProcessStarter
{
    /// <inheritdoc/>
    public int Start(string path, IReadOnlyList<string> arguments)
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
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The process could not be started.");
        return process.Id;
    }
}
