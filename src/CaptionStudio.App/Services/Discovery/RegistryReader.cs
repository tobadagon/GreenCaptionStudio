using System.IO;
using System.Security;
using CaptionStudio.App.Services.Abstractions;
using Microsoft.Win32;

namespace CaptionStudio.App.Services.Discovery;

/// <summary>
/// Production <see cref="IRegistryReader"/> over the real 64-bit registry of
/// the local machine. Read-only: keys are opened without write access and
/// nothing is ever written.
/// </summary>
public sealed class RegistryReader : IRegistryReader
{
    /// <inheritdoc/>
    public string? GetLocalMachineString(string subKey, string valueName)
    {
        try
        {
            using RegistryKey baseKey = OpenLocalMachine64();
            using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            // Missing, access denied or otherwise unreadable: report as null.
            return null;
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetLocalMachineSubKeyNames(string subKey)
    {
        try
        {
            using RegistryKey baseKey = OpenLocalMachine64();
            using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            // Missing, access denied or otherwise unreadable: report as empty.
            return [];
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetCurrentUserSubKeyNames(string subKey)
    {
        try
        {
            using RegistryKey baseKey = OpenCurrentUser64();
            using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            // Missing, access denied or otherwise unreadable: report as empty.
            return [];
        }
    }

    private static RegistryKey OpenLocalMachine64() =>
        RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static RegistryKey OpenCurrentUser64() =>
        RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
}