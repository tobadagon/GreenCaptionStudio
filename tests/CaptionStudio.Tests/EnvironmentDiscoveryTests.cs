using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Discovery;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="EnvironmentDiscovery"/>. Everything runs against
/// private fakes with made-up <c>X:\</c> paths; none of these tests creates
/// <see cref="FileSystemReader"/> or <see cref="RegistryReader"/>, touches a
/// real file, the real registry or a real process.
/// </summary>
public class EnvironmentDiscoveryTests
{
    private const string SystemDirectory = @"X:\Win\System32";
    private const string WindowsDirectory = @"X:\Win";
    private const string LiveCaptionsPath = @"X:\Win\System32\LiveCaptions.exe";
    private const string SbieSvcKey = @"SYSTEM\CurrentControlSet\Services\SbieSvc";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWowKey = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string SpeechPackagesKey = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static EnvironmentDiscovery NewDiscovery(FakeFileSystem files, FakeRegistry registry) =>
        new(files, registry, SystemDirectory, WindowsDirectory);

    // ---- everything found ----

    [Fact]
    public void Discover_EverythingFound_ReportsPathsAndVersions()
    {
        const string sandboxieExe = @"X:\Apps\Sandboxie-Plus\Start.exe";
        var files = new FakeFileSystem()
            .AddExisting(LiveCaptionsPath)
            .AddVersion(LiveCaptionsPath, "10.2501.15.0")
            .AddExisting(sandboxieExe)
            .AddVersion(sandboxieExe, "1.15.12")
            .AddText(@"X:\Win\Sandboxie.ini", "[Work]\r\nKey=Value\r\n[Play]\r\n");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\Apps\Sandboxie-Plus\SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.LiveCaptions.IsFound);
        Assert.Equal(LiveCaptionsPath, report.LiveCaptions.Path);
        Assert.Equal("10.2501.15.0", report.LiveCaptions.Version);
        Assert.Contains("Live Captions", report.LiveCaptions.Detail);

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
        Assert.Equal("1.15.12", report.SandboxiePlus.Version);
        Assert.Contains("Sandboxie-Plus", report.SandboxiePlus.Detail);

        Assert.True(report.Sandboxes.IsReadable);
        Assert.Equal(["Work", "Play"], report.Sandboxes.Names);
        Assert.Contains("sandboxes", report.Sandboxes.Detail);
    }

    [Fact]
    public void Discover_NothingInstalled_ReportsEverythingMissing()
    {
        EnvironmentReport report = NewDiscovery(new FakeFileSystem(), new FakeRegistry()).Discover();

        Assert.False(report.LiveCaptions.IsFound);
        Assert.Null(report.LiveCaptions.Path);
        Assert.Null(report.LiveCaptions.Version);
        Assert.Contains("Live Captions", report.LiveCaptions.Detail);

        Assert.False(report.SandboxiePlus.IsFound);
        Assert.Null(report.SandboxiePlus.Path);
        Assert.Null(report.SandboxiePlus.Version);
        Assert.Contains("Sandboxie-Plus", report.SandboxiePlus.Detail);

        Assert.False(report.Sandboxes.IsReadable);
        Assert.Empty(report.Sandboxes.Names);
        Assert.Contains("Sandboxie.ini", report.Sandboxes.Detail);

        Assert.Empty(report.SpeechLanguages);
    }

    // ---- speech languages ----

    [Fact]
    public void Discover_SpeechPackages_FindsUniqueSortedLanguages()
    {
        var registry = new FakeRegistry()
            .AddSubKeys(
                SpeechPackagesKey,
                "MicrosoftWindows.Speech.es-MX.1_1.0.13.0_x64__cw5n1h2txyewy",
                "MicrosoftWindows.Speech.en-US.1_1.0.13.0_x64__cw5n1h2txyewy",
                "microsoftwindows.speech.ES-mx.1_1.0.13.0_x64__cw5n1h2txyewy",
                "MicrosoftWindows.Speech..1_1.0.13.0_x64__cw5n1h2txyewy",
                "Microsoft.Store.1_1.0.13.0_x64__cw5n1h2txyewy");

        EnvironmentReport report = NewDiscovery(new FakeFileSystem(), registry).Discover();

        Assert.Equal(["en-US", "es-MX"], report.SpeechLanguages);
    }

    // ---- the service ImagePath value ----

    [Fact]
    public void Discover_QuotedImagePathWithArguments_FindsStartExe()
    {
        const string sandboxieExe = @"X:\Sbie Dir\Start.exe";
        const string serviceExe = @"X:\Sbie Dir\SbieSvc.exe";
        var files = new FakeFileSystem().AddExisting(sandboxieExe);
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", "\"" + serviceExe + "\" /min");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_UnquotedImagePathWithSpaces_FindsStartExe()
    {
        const string sandboxieExe = @"X:\Sbie Dir\Start.exe";
        const string serviceExe = @"X:\Sbie Dir\SbieSvc.exe";
        var files = new FakeFileSystem().AddExisting(sandboxieExe);
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", serviceExe + " --hidden");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_DevicePrefixedImagePath_FindsStartExe()
    {
        const string sandboxieExe = @"X:\Sbie\Start.exe";
        const string serviceExe = @"X:\Sbie\SbieSvc.exe";
        var files = new FakeFileSystem().AddExisting(sandboxieExe);
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"\??\" + serviceExe);

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_StaleServicePath_FallsBackToUninstallEntry()
    {
        const string uninstallFolder = @"X:\NewSbie";
        var files = new FakeFileSystem()
            .AddExisting(@"X:\OldSbie\Start.exe.moved") // the service folder no longer holds Start.exe
            .AddExisting(uninstallFolder + @"\Start.exe")
            .AddVersion(uninstallFolder + @"\Start.exe", "1.15.12");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\OldSbie\SbieSvc.exe")
            .AddSubKeys(UninstallKey, "{Sandboxie-Plus-Guid}")
            .AddValue(UninstallKey + @"\{Sandboxie-Plus-Guid}", "DisplayName", "Sandboxie-Plus")
            .AddValue(UninstallKey + @"\{Sandboxie-Plus-Guid}", "InstallLocation", uninstallFolder + @"\");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(uninstallFolder + @"\Start.exe", report.SandboxiePlus.Path);
        Assert.Equal("1.15.12", report.SandboxiePlus.Version);
    }

    // ---- the uninstall entries ----

    [Fact]
    public void Discover_NoServiceValue_FindsEntryInWow6432Node()
    {
        const string sandboxieExe = @"X:\Sbie\Start.exe";
        var files = new FakeFileSystem().AddExisting(sandboxieExe);
        var registry = new FakeRegistry()
            .AddSubKeys(UninstallWowKey, "{Guid}")
            .AddValue(UninstallWowKey + @"\{Guid}", "DisplayName", "sandboxie-plus")
            .AddValue(UninstallWowKey + @"\{Guid}", "InstallLocation", @"X:\Sbie");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_ServicePathAndUninstallEntry_UsesServicePath()
    {
        var files = new FakeFileSystem()
            .AddExisting(@"X:\ServiceDir\Start.exe")
            .AddExisting(@"X:\UninstallDir\Start.exe");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\ServiceDir\SbieSvc.exe")
            .AddSubKeys(UninstallKey, "{Guid}")
            .AddValue(UninstallKey + @"\{Guid}", "DisplayName", "Sandboxie-Plus")
            .AddValue(UninstallKey + @"\{Guid}", "InstallLocation", @"X:\UninstallDir");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.Equal(@"X:\ServiceDir\Start.exe", report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_UninstallEntryWithAnotherName_IsNotUsed()
    {
        var files = new FakeFileSystem().AddExisting(@"X:\Other\Start.exe");
        var registry = new FakeRegistry()
            .AddSubKeys(UninstallKey, "{Guid}")
            .AddValue(UninstallKey + @"\{Guid}", "DisplayName", "Sandboxie")
            .AddValue(UninstallKey + @"\{Guid}", "InstallLocation", @"X:\Other");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.False(report.SandboxiePlus.IsFound);
        Assert.Null(report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_UnreadableServiceKey_FallsBackToUninstallEntry()
    {
        const string sandboxieExe = @"X:\Sbie\Start.exe";
        var files = new FakeFileSystem().AddExisting(sandboxieExe);
        var registry = new FakeRegistry()
            .AddUnreadable(SbieSvcKey)
            .AddSubKeys(UninstallKey, "{Guid}")
            .AddValue(UninstallKey + @"\{Guid}", "DisplayName", "Sandboxie-Plus")
            .AddValue(UninstallKey + @"\{Guid}", "InstallLocation", @"X:\Sbie");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(sandboxieExe, report.SandboxiePlus.Path);
    }

    // ---- candidate folders must be fully qualified ----

    [Fact]
    public void Discover_RelativeImagePath_IsIgnored()
    {
        // The fake holds the matching relative Start.exe, so only the
        // fully-qualified check keeps this candidate out.
        var files = new FakeFileSystem().AddExisting(@"SbieDir\Start.exe");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"SbieDir\SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.False(report.SandboxiePlus.IsFound);
        Assert.Null(report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_BareServiceExeName_IsIgnored()
    {
        var files = new FakeFileSystem().AddExisting("Start.exe");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", "SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.False(report.SandboxiePlus.IsFound);
        Assert.Null(report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_RelativeInstallLocation_IsIgnored()
    {
        var files = new FakeFileSystem().AddExisting(@"RelSbie\Start.exe");
        var registry = new FakeRegistry()
            .AddSubKeys(UninstallKey, "{Guid}")
            .AddValue(UninstallKey + @"\{Guid}", "DisplayName", "Sandboxie-Plus")
            .AddValue(UninstallKey + @"\{Guid}", "InstallLocation", "RelSbie");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.False(report.SandboxiePlus.IsFound);
        Assert.Null(report.SandboxiePlus.Path);
    }

    [Fact]
    public void Discover_QuotedInstallLocation_QuotesAreStripped()
    {
        var files = new FakeFileSystem().AddExisting(@"X:\Sbie\Start.exe");
        var registry = new FakeRegistry()
            .AddSubKeys(UninstallWowKey, "{Guid}")
            .AddValue(UninstallWowKey + @"\{Guid}", "DisplayName", "Sandboxie-Plus")
            .AddValue(UninstallWowKey + @"\{Guid}", "InstallLocation", @"""X:\Sbie""");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.SandboxiePlus.IsFound);
        Assert.Equal(@"X:\Sbie\Start.exe", report.SandboxiePlus.Path);
    }

    // ---- Sandboxie.ini ----

    [Fact]
    public void Discover_UnreadableIni_ReportsNotReadable()
    {
        var files = new FakeFileSystem().AddUnreadable(@"X:\Win\Sandboxie.ini");

        EnvironmentReport report = NewDiscovery(files, new FakeRegistry()).Discover();

        Assert.False(report.Sandboxes.IsReadable);
        Assert.Empty(report.Sandboxes.Names);
        Assert.Contains("Sandboxie.ini", report.Sandboxes.Detail);
    }

    [Fact]
    public void Discover_UnreadableIniWithSandboxiePlus_ReportsSetup()
    {
        const string sandboxieExe = @"X:\Sbie\Start.exe";
        var files = new FakeFileSystem()
            .AddExisting(sandboxieExe)
            .AddUnreadable(@"X:\Win\Sandboxie.ini");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\Sbie\SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.False(report.Sandboxes.IsReadable);
        Assert.Equal(
            "Sandboxie-Plus is not set up yet. Open it once from the Start menu and finish its setup, then press Look again.",
            report.Sandboxes.Detail);
    }

    [Fact]
    public void Discover_MissingWindowsIni_FallsBackToSandboxieFolder()
    {
        var files = new FakeFileSystem()
            .AddExisting(@"X:\Sbie\Start.exe")
            .AddText(@"X:\Sbie\Sandboxie.ini", "[Work]\r\n");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\Sbie\SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.True(report.Sandboxes.IsReadable);
        Assert.Equal(["Work"], report.Sandboxes.Names);
    }

    [Fact]
    public void Discover_WindowsIniExists_ItIsUsed()
    {
        var files = new FakeFileSystem()
            .AddText(@"X:\Win\Sandboxie.ini", "[WinBox]\r\n")
            .AddText(@"X:\Sbie\Sandboxie.ini", "[FolderBox]\r\n");
        var registry = new FakeRegistry()
            .AddValue(SbieSvcKey, "ImagePath", @"X:\Sbie\SbieSvc.exe");

        EnvironmentReport report = NewDiscovery(files, registry).Discover();

        Assert.Equal(["WinBox"], report.Sandboxes.Names);
    }

    [Fact]
    public void Discover_EmptyIni_IsReadableWithoutBoxes()
    {
        var files = new FakeFileSystem().AddText(@"X:\Win\Sandboxie.ini", "");

        EnvironmentReport report = NewDiscovery(files, new FakeRegistry()).Discover();

        Assert.True(report.Sandboxes.IsReadable);
        Assert.Empty(report.Sandboxes.Names);
        Assert.Contains("No sandboxes", report.Sandboxes.Detail);
    }

    // ---- versions ----

    [Fact]
    public void Discover_VersionUnavailable_StillReportsFound()
    {
        var files = new FakeFileSystem().AddExisting(LiveCaptionsPath);

        EnvironmentReport report = NewDiscovery(files, new FakeRegistry()).Discover();

        Assert.True(report.LiveCaptions.IsFound);
        Assert.Null(report.LiveCaptions.Version);
        Assert.Contains("found", report.LiveCaptions.Detail);
    }

    /// <summary>
    /// In-memory file system with made-up <c>X:\</c> paths. Paths are matched
    /// ignoring case, like Windows. A file added with <see cref="AddUnreadable"/>
    /// exists but cannot be read.
    /// </summary>
    private sealed class FakeFileSystem : IFileSystemReader
    {
        private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _versions = new(StringComparer.OrdinalIgnoreCase);

        public FakeFileSystem AddExisting(string path)
        {
            _existing.Add(path);
            return this;
        }

        public FakeFileSystem AddText(string path, string text)
        {
            _existing.Add(path);
            _texts[path] = text;
            return this;
        }

        public FakeFileSystem AddUnreadable(string path)
        {
            _existing.Add(path);
            _unreadable.Add(path);
            return this;
        }

        public FakeFileSystem AddVersion(string path, string version)
        {
            _versions[path] = version;
            return this;
        }

        public bool FileExists(string path) => _existing.Contains(path);

        public string? ReadAllText(string path) =>
            _existing.Contains(path) && !_unreadable.Contains(path)
                ? _texts.GetValueOrDefault(path)
                : null;

        public string? GetFileVersion(string path) =>
            _existing.Contains(path) ? _versions.GetValueOrDefault(path) : null;
    }

    /// <summary>
    /// In-memory registry with made-up subkey paths. Lookups match ignoring
    /// case, like Windows. A subkey added with <see cref="AddUnreadable"/>
    /// reads as missing.
    /// </summary>
    private sealed class FakeRegistry : IRegistryReader
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _subKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

        public FakeRegistry AddValue(string subKey, string valueName, string value)
        {
            _values[subKey + "\\" + valueName] = value;
            return this;
        }

        public FakeRegistry AddSubKeys(string subKey, params string[] names)
        {
            _subKeys[subKey] = [.. names];
            return this;
        }

        public FakeRegistry AddUnreadable(string subKey)
        {
            _unreadable.Add(subKey);
            return this;
        }

        public string? GetLocalMachineString(string subKey, string valueName) =>
            _unreadable.Contains(subKey)
                ? null
                : _values.GetValueOrDefault(subKey + "\\" + valueName);

        public IReadOnlyList<string> GetLocalMachineSubKeyNames(string subKey)
        {
            if (_unreadable.Contains(subKey))
            {
                return [];
            }

            return _subKeys.TryGetValue(subKey, out var names) ? names : [];
        }

        public IReadOnlyList<string> GetCurrentUserSubKeyNames(string subKey)
        {
            if (_unreadable.Contains(subKey))
            {
                return [];
            }

            return _subKeys.TryGetValue(subKey, out var names) ? names : [];
        }
    }
}