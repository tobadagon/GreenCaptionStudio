namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Read-only access to the file system for environment discovery. A missing
/// or unreadable file is reported as false or null; nothing is ever written,
/// created or deleted.
/// </summary>
public interface IFileSystemReader
{
    /// <summary>True when a file exists at <paramref name="path"/>.</summary>
    /// <param name="path">The full path to test.</param>
    bool FileExists(string path);

    /// <summary>
    /// Reads the whole text file, detecting the encoding from the byte order
    /// mark. Returns null when the file is missing or unreadable.
    /// </summary>
    /// <param name="path">The full path of the file to read.</param>
    string? ReadAllText(string path);

    /// <summary>
    /// Returns the file version string of the file, or null when the file is
    /// missing or has no version.
    /// </summary>
    /// <param name="path">The full path of the file.</param>
    string? GetFileVersion(string path);
}