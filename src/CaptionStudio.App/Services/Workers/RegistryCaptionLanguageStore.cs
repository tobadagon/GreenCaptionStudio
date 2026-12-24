using System.IO;
using System.Security;
using CaptionStudio.App.Services.Abstractions;
using Microsoft.Win32;

namespace CaptionStudio.App.Services.Workers;

/// <summary>
/// The Live Captions language setting in the current user's registry hive.
/// Writes are guarded by <see cref="ISandboxCheck"/>: the host setting belongs
/// to the user and is never changed by a non-sandboxed worker.
/// </summary>
public sealed class RegistryCaptionLanguageStore : ICaptionLanguageStore
{
    private const string KeyPath = @"Software\Microsoft\LiveCaptions\UI";
    private const string ValueName = "CaptionLanguage";
    private readonly ISandboxCheck _sandbox;

    /// <summary>Creates a store guarded by the current process's sandbox state.</summary>
    public RegistryCaptionLanguageStore(ISandboxCheck sandbox)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        _sandbox = sandbox;
    }

    /// <inheritdoc/>
    public string? Read()
    {
        try
        {
            using RegistryKey baseKey = OpenCurrentUser();
            using RegistryKey? key = baseKey.OpenSubKey(KeyPath, writable: false);
            return key?.GetValue(ValueName) as string;
        }
        catch (Exception ex) when (ex is SecurityException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">
    /// The current process is not sandboxed. No registry key is opened in that case.
    /// </exception>
    public void Write(string language)
    {
        ArgumentNullException.ThrowIfNull(language);
        if (!_sandbox.IsSandboxed)
        {
            throw new InvalidOperationException(
                "The Live Captions language can only be written inside a sandbox.");
        }

        using RegistryKey baseKey = OpenCurrentUser();
        using RegistryKey key = baseKey.CreateSubKey(KeyPath, writable: true);
        key.SetValue(ValueName, language, RegistryValueKind.String);
    }

    private static RegistryKey OpenCurrentUser() =>
        RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
}
