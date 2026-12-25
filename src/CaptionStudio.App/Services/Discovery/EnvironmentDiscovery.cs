using System.IO;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Discovery;

/// <summary>
/// Finds Live Captions, Sandboxie-Plus and its sandbox boxes on this machine.
/// Read-only: nothing is started, changed or written. Every path used comes
/// from the injected directories or from what discovery finds; missing and
/// unreadable items are reported, never thrown.
/// </summary>
public sealed class EnvironmentDiscovery : IEnvironmentDiscovery
{
    private const string LiveCaptionsExeName = "LiveCaptions.exe";
    private const string SandboxieStartExeName = "Start.exe";
    private const string SandboxieIniFileName = "Sandboxie.ini";

    private const string SbieSvcKeyPath = @"SYSTEM\CurrentControlSet\Services\SbieSvc";
    private const string ImagePathValueName = "ImagePath";
    private const string UninstallKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWowKeyPath = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string DisplayNameValueName = "DisplayName";
    private const string InstallLocationValueName = "InstallLocation";
    private const string SandboxiePlusNamePrefix = "Sandboxie-Plus";
    private const string SpeechPackagesKeyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    private const string SpeechPackagePrefix = "MicrosoftWindows.Speech.";

    private static readonly string[] UninstallKeyPaths = [UninstallKeyPath, UninstallWowKeyPath];
    private static readonly string DevicePrefix = @"\??\";

    private readonly IFileSystemReader _files;
    private readonly IRegistryReader _registry;
    private readonly string _systemDirectory;
    private readonly string _windowsDirectory;

    /// <param name="files">The file system to probe.</param>
    /// <param name="registry">The registry to probe.</param>
    /// <param name="systemDirectory">The Windows system directory.</param>
    /// <param name="windowsDirectory">The Windows directory.</param>
    public EnvironmentDiscovery(
        IFileSystemReader files,
        IRegistryReader registry,
        string systemDirectory,
        string windowsDirectory)
    {
        _files = files;
        _registry = registry;
        _systemDirectory = systemDirectory;
        _windowsDirectory = windowsDirectory;
    }

    /// <inheritdoc/>
    public EnvironmentReport Discover()
    {
        ComponentInfo liveCaptions = DiscoverLiveCaptions();
        ComponentInfo sandboxiePlus = DiscoverSandboxiePlus();
        string? sandboxieFolder = sandboxiePlus.Path is null
            ? null
            : Path.GetDirectoryName(sandboxiePlus.Path);
        SandboxList sandboxes = DiscoverSandboxBoxes(sandboxieFolder, sandboxiePlus.IsFound);
        return new EnvironmentReport(liveCaptions, sandboxiePlus, sandboxes)
        {
            SpeechLanguages = DiscoverSpeechLanguages(),
        };
    }

    private IReadOnlyList<string> DiscoverSpeechLanguages()
    {
        SortedSet<string> languages = new(StringComparer.OrdinalIgnoreCase);
        foreach (string packageName in _registry.GetCurrentUserSubKeyNames(SpeechPackagesKeyPath))
        {
            if (!packageName.StartsWith(SpeechPackagePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string language = packageName[SpeechPackagePrefix.Length..];
            int dot = language.IndexOf('.');
            if (dot >= 0)
            {
                language = language[..dot];
            }

            if (language.Length > 0)
            {
                languages.Add(language);
            }
        }

        return new List<string>(languages);
    }

    private ComponentInfo DiscoverLiveCaptions()
    {
        string path = Path.Combine(_systemDirectory, LiveCaptionsExeName);
        if (!_files.FileExists(path))
        {
            return new ComponentInfo(
                false, null, null,
                "Live Captions was not found. Live caption reading needs it.");
        }

        string? version = _files.GetFileVersion(path);
        return new ComponentInfo(true, path, version, DescribeFound("Live Captions", version));
    }

    private ComponentInfo DiscoverSandboxiePlus()
    {
        string? startExePath = FindSandboxieStartExe();
        if (startExePath is null)
        {
            return new ComponentInfo(
                false, null, null,
                "Sandboxie-Plus was not found. Running the translator in a sandbox needs it.");
        }

        string? version = _files.GetFileVersion(startExePath);
        return new ComponentInfo(true, startExePath, version, DescribeFound("Sandboxie-Plus", version));
    }

    private static string DescribeFound(string productName, string? version) =>
        version is null
            ? $"{productName} was found."
            : $"{productName} {version} was found.";

    /// <summary>
    /// Finds the full path of Sandboxie's Start.exe. The service ImagePath
    /// comes first, then the uninstall entries of the 64-bit and the
    /// WOW6432Node uninstall keys; the first candidate whose folder really
    /// contains Start.exe wins. Returns null when no candidate does.
    /// </summary>
    private string? FindSandboxieStartExe()
    {
        string? serviceFolder = GetFolderFromImagePath(
            _registry.GetLocalMachineString(SbieSvcKeyPath, ImagePathValueName));
        if (serviceFolder is not null && HasStartExe(serviceFolder))
        {
            return Path.Combine(serviceFolder, SandboxieStartExeName);
        }

        foreach (string uninstallKeyPath in UninstallKeyPaths)
        {
            foreach (string subKeyName in _registry.GetLocalMachineSubKeyNames(uninstallKeyPath))
            {
                string subKeyPath = uninstallKeyPath + "\\" + subKeyName;
                string? displayName = _registry.GetLocalMachineString(subKeyPath, DisplayNameValueName);
                if (displayName is null
                    || !displayName.StartsWith(SandboxiePlusNamePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? installLocation = _registry.GetLocalMachineString(subKeyPath, InstallLocationValueName);
                if (string.IsNullOrWhiteSpace(installLocation))
                {
                    continue;
                }

                string folder = StripSurroundingQuotes(installLocation.Trim());
                if (HasStartExe(folder))
                {
                    return Path.Combine(folder, SandboxieStartExeName);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// True when the folder is a fully qualified path that really contains
    /// Start.exe. Relative folders are rejected: they would resolve against
    /// the current directory, which must not happen for a path that may be
    /// launched later.
    /// </summary>
    private bool HasStartExe(string folder) =>
        Path.IsPathFullyQualified(folder)
        && _files.FileExists(Path.Combine(folder, SandboxieStartExeName));

    /// <summary>
    /// Removes one pair of surrounding double quotes and the whitespace
    /// inside them, when the value is wrapped in quotes.
    /// </summary>
    private static string StripSurroundingQuotes(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
        {
            return value[1..^1].Trim();
        }

        return value;
    }

    /// <summary>
    /// Turns the ImagePath value of a service into the folder of its
    /// executable. The value may be quoted, may carry arguments after the
    /// executable, may start with the <c>\??\</c> device prefix and may
    /// contain environment variables. Returns null when no folder can be
    /// derived.
    /// </summary>
    internal static string? GetFolderFromImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return null;
        }

        string value = Environment.ExpandEnvironmentVariables(imagePath.Trim());

        if (value.StartsWith(DevicePrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[DevicePrefix.Length..];
        }

        string executable;
        if (value.StartsWith('"'))
        {
            int closingQuote = value.IndexOf('"', 1);
            executable = closingQuote > 1 ? value[1..closingQuote] : value[1..];
        }
        else
        {
            // Unquoted: the executable ends at the first ".exe" (a path may
            // contain spaces); everything after it is arguments.
            int exeEnd = value.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            executable = exeEnd >= 0 ? value[..(exeEnd + 4)] : FirstWord(value);
        }

        if (executable.Length == 0)
        {
            return null;
        }

        return Path.GetDirectoryName(executable);
    }

    private static string FirstWord(string value)
    {
        int space = value.IndexOf(' ');
        return space < 0 ? value : value[..space];
    }

    /// <summary>
    /// Reads Sandboxie.ini: from the Windows directory first, then from the
    /// Sandboxie folder when the one in the Windows directory could not be
    /// read. Returns null only when neither can be read.
    /// </summary>
    private SandboxList DiscoverSandboxBoxes(string? sandboxieFolder, bool sandboxiePlusFound)
    {
        string? iniText = _files.ReadAllText(Path.Combine(_windowsDirectory, SandboxieIniFileName));
        if (iniText is null && sandboxieFolder is not null)
        {
            iniText = _files.ReadAllText(Path.Combine(sandboxieFolder, SandboxieIniFileName));
        }

        if (iniText is null)
        {
            return new SandboxList(
                false, [],
                sandboxiePlusFound
                    ? "Sandboxie-Plus is not set up yet. Open it once from the Start menu and finish its setup, then press Look again."
                    : "Sandboxie.ini could not be read. Choosing a sandbox for the translator needs it.");
        }

        IReadOnlyList<string> names = SandboxieIniParser.GetBoxNames(iniText);
        string detail = names.Count switch
        {
            0 => "No sandboxes were found.",
            1 => "1 sandbox was found.",
            var count => $"{count} sandboxes were found.",
        };
        return new SandboxList(true, names, detail);
    }
}