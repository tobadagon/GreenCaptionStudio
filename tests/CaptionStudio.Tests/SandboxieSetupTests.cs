using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Setup;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for creating the application's own sandbox.</summary>
public class SandboxieSetupTests
{
    private const string Folder = @"X:\Sandboxie";
    private const string StartPath = Folder + @"\Start.exe";
    private const string SbieIniPath = Folder + @"\SbieIni.exe";

    [Fact]
    public async Task MissingSandboxie_ReturnsSandboxieMissingWithoutRunning()
    {
        var discovery = new FakeDiscovery(_ => Report([], found: false, path: null));
        var runner = new FakeRunner();

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.SandboxieMissing, result);
        Assert.Empty(runner.Calls);
        Assert.Equal(1, discovery.Count);
    }

    [Fact]
    public async Task MissingSbieIni_ReturnsSandboxieMissingWithoutRunning()
    {
        var discovery = new FakeDiscovery(_ => Report([]));
        var runner = new FakeRunner();
        var files = new FakeFiles(StartPath);

        SandboxSetupResult result = await NewSetup(discovery, runner, files).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.SandboxieMissing, result);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task BoxAlreadyThere_ReturnsReadyWithoutRunning()
    {
        var discovery = new FakeDiscovery(_ => Report(["greencaptionstudio"]));
        var runner = new FakeRunner();

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Ready, result);
        Assert.Empty(runner.Calls);
        Assert.Equal(1, discovery.Count);
    }

    [Fact]
    public async Task Ensure_UsesExactCallsInOrderAndOnlyOwnBoxName()
    {
        var discovery = new FakeDiscovery(call => call == 1 ? Report([]) : Report([SandboxieSetup.BoxName]));
        var runner = new FakeRunner();

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Ready, result);
        string[][] expected =
        [
            ["set", SandboxieSetup.BoxName, "Enabled", "y"],
            ["set", SandboxieSetup.BoxName, "ConfigLevel", "10"],
            ["set", SandboxieSetup.BoxName, "BlockNetworkFiles", "y"],
            ["set", SandboxieSetup.BoxName, "UseFileDeleteV2", "y"],
            ["set", SandboxieSetup.BoxName, "Template", "AutoRecoverIgnore"],
            ["append", SandboxieSetup.BoxName, "Template", "LingerPrograms"],
            ["append", SandboxieSetup.BoxName, "Template", "BlockPorts"],
            ["append", SandboxieSetup.BoxName, "Template", "qWave"],
            ["append", SandboxieSetup.BoxName, "Template", "FileCopy"],
            ["append", SandboxieSetup.BoxName, "Template", "SkipHook"],
            ["append", SandboxieSetup.BoxName, "Template", "OpenBluetooth"],
        ];
        Assert.Equal(expected.Length + 1, runner.Calls.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(SbieIniPath, runner.Calls[i].Path);
            Assert.Equal(expected[i], runner.Calls[i].Arguments);
            Assert.Equal(SandboxieSetup.BoxName, runner.Calls[i].Arguments[1]);
        }

        Assert.Equal(StartPath, runner.Calls[^1].Path);
        Assert.Equal(["/reload"], runner.Calls[^1].Arguments);
    }

    [Fact]
    public async Task NonzeroExitCode_StillRunsEveryCallAndUsesReadback()
    {
        var discovery = new FakeDiscovery(call => call == 1 ? Report([]) : Report([SandboxieSetup.BoxName]));
        var runner = new FakeRunner { ExitCode = call => call == 3 ? 1 : 0 };

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Ready, result);
        Assert.Equal(12, runner.Calls.Count);
        Assert.Equal(2, discovery.Count);
    }

    [Fact]
    public async Task BoxAppearsAtThirdLook_ReturnsReady()
    {
        var discovery = new FakeDiscovery(call => call == 3 ? Report([SandboxieSetup.BoxName]) : Report([]));
        var runner = new FakeRunner();

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Ready, result);
        Assert.Equal(3, discovery.Count);
    }

    [Fact]
    public async Task BoxNeverAppears_ReturnsFailedAfterFiveReadbacks()
    {
        var discovery = new FakeDiscovery(_ => Report([]));
        var runner = new FakeRunner();

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Failed, result);
        Assert.Equal(6, discovery.Count);
    }

    [Fact]
    public async Task RunnerThrows_ReturnsFailed()
    {
        var discovery = new FakeDiscovery(_ => Report([]));
        var runner = new FakeRunner { Exception = new InvalidOperationException() };

        SandboxSetupResult result = await NewSetup(discovery, runner).EnsureAsync(CancellationToken.None);

        Assert.Equal(SandboxSetupResult.Failed, result);
        Assert.Single(runner.Calls);
    }

    private static SandboxieSetup NewSetup(
        FakeDiscovery discovery,
        FakeRunner runner,
        FakeFiles? files = null) =>
        new(discovery, runner, files ?? new FakeFiles(StartPath, SbieIniPath), TimeSpan.Zero);

    private static EnvironmentReport Report(
        string[] names,
        bool found = true,
        string? path = StartPath) =>
        new(
            new ComponentInfo(false, null, null, "Not needed."),
            new ComponentInfo(found, path, null, "Sandboxie-Plus."),
            new SandboxList(true, names, "Sandboxes."));

    private sealed record RunCall(string Path, string[] Arguments);

    private sealed class FakeDiscovery : IEnvironmentDiscovery
    {
        private readonly Func<int, EnvironmentReport> _report;

        public FakeDiscovery(Func<int, EnvironmentReport> report) => _report = report;

        public int Count { get; private set; }

        public EnvironmentReport Discover() => _report(++Count);
    }

    private sealed class FakeRunner : IProgramRunner
    {
        public List<RunCall> Calls { get; } = [];

        public Func<int, int> ExitCode { get; init; } = _ => 0;

        public Exception? Exception { get; init; }

        public Task<int> RunAsync(
            string path,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            Calls.Add(new RunCall(path, arguments.ToArray()));
            if (Exception is not null)
            {
                throw Exception;
            }

            return Task.FromResult(ExitCode(Calls.Count));
        }

        public void Open(string address) => throw new InvalidOperationException("Open must not be called.");
    }

    private sealed class FakeFiles : IFileSystemReader
    {
        private readonly HashSet<string> _existing;

        public FakeFiles(params string[] paths) =>
            _existing = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);

        public bool FileExists(string path) => _existing.Contains(path);

        public string? ReadAllText(string path) => null;

        public string? GetFileVersion(string path) => null;
    }
}
