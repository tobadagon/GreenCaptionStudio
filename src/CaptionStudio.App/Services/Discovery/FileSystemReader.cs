using System.Diagnostics;
using System.IO;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Discovery;

/// <summary>
/// Production <see cref="IFileSystemReader"/> over the real file system.
/// Read-only: no file is created, changed or deleted.
/// </summary>
public sealed class FileSystemReader : IFileSystemReader
{
    /// <inheritdoc/>
    public bool FileExists(string path) => File.Exists(path);

    /// <inheritdoc/>
    public string? ReadAllText(string path)
    {
        try
        {
            // File.ReadAllText detects the encoding from the byte order mark
            // (Sandboxie.ini is usually UTF-16).
            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            // Missing, locked or otherwise unreadable: report as unreadable.
            return null;
        }
    }

    /// <inheritdoc/>
    public string? GetFileVersion(string path)
    {
        try
        {
            string? version = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return string.IsNullOrWhiteSpace(version) ? null : version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            // No version available: report as null.
            return null;
        }
    }
}