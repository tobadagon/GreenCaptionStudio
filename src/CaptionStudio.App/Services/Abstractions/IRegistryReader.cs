namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Read-only access to the 64-bit local machine registry for environment
/// discovery. By design there are no write members. A missing or unreadable
/// key is reported as null or as an empty list; nothing is ever changed.
/// </summary>
public interface IRegistryReader
{
    /// <summary>
    /// Reads a string value under the given local machine subkey, or returns
    /// null when the key, the value or the access is missing.
    /// </summary>
    /// <param name="subKey">
    /// The subkey path below HKEY_LOCAL_MACHINE, for example
    /// <c>SYSTEM\CurrentControlSet\Services\SbieSvc</c>.
    /// </param>
    /// <param name="valueName">The name of the value to read.</param>
    string? GetLocalMachineString(string subKey, string valueName);

    /// <summary>
    /// Returns the names of the subkeys of the given local machine subkey, or
    /// an empty list when the key is missing or unreadable.
    /// </summary>
    /// <param name="subKey">The subkey path below HKEY_LOCAL_MACHINE.</param>
    IReadOnlyList<string> GetLocalMachineSubKeyNames(string subKey);

    /// <summary>
    /// Returns the names of the subkeys of the given current user subkey, or
    /// an empty list when the key is missing or unreadable.
    /// </summary>
    /// <param name="subKey">The subkey path below HKEY_CURRENT_USER.</param>
    IReadOnlyList<string> GetCurrentUserSubKeyNames(string subKey);
}