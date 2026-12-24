using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Setup;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for winget argument and exit-code handling.</summary>
public class WingetInstallerTests
{
    private const string Id = "Example.Package";
    private const string WingetPath = @"C:\Fake\winget.exe";

    [Fact]
    public async Task Methods_UseExactArguments()
    {
        var runner = new FakeRunner();
        var installer = NewInstaller(runner);

        await installer.InstallAsync(Id, CancellationToken.None);
        await installer.UpdateAsync(Id, CancellationToken.None);
        await installer.CheckForUpdateAsync(Id, CancellationToken.None);

        Assert.Equal(3, runner.Calls.Count);
        AssertCall(runner.Calls[0], ["install", "--id", Id, "--exact", "--source", "winget", "--silent",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]);
        AssertCall(runner.Calls[1], ["upgrade", "--id", Id, "--exact", "--source", "winget", "--silent",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]);
        AssertCall(runner.Calls[2], ["list", "--id", Id, "--exact", "--upgrade-available", "--source", "winget",
            "--accept-source-agreements", "--disable-interactivity"]);
    }

    [Theory]
    [InlineData(0, InstallResult.Done, InstallResult.Done, InstallResult.UpdateAvailable)]
    [InlineData(-1978335189, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent)]
    [InlineData(-1978335135, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent)]
    [InlineData(-1978334963, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent, InstallResult.AlreadyCurrent)]
    [InlineData(-1978335212, InstallResult.Failed, InstallResult.Failed, InstallResult.AlreadyCurrent)]
    [InlineData(-1978334964, InstallResult.Cancelled, InstallResult.Cancelled, InstallResult.Cancelled)]
    [InlineData(-1978334967, InstallResult.RestartNeeded, InstallResult.RestartNeeded, InstallResult.RestartNeeded)]
    [InlineData(-1978334966, InstallResult.RestartNeeded, InstallResult.RestartNeeded, InstallResult.RestartNeeded)]
    [InlineData(-1978334965, InstallResult.RestartNeeded, InstallResult.RestartNeeded, InstallResult.RestartNeeded)]
    [InlineData(-1978334975, InstallResult.InUse, InstallResult.InUse, InstallResult.InUse)]
    [InlineData(-1978334959, InstallResult.InUse, InstallResult.InUse, InstallResult.InUse)]
    [InlineData(-1978334969, InstallResult.NoInternet, InstallResult.NoInternet, InstallResult.NoInternet)]
    [InlineData(-1978335174, InstallResult.Blocked, InstallResult.Blocked, InstallResult.Blocked)]
    [InlineData(-1978334961, InstallResult.Blocked, InstallResult.Blocked, InstallResult.Blocked)]
    [InlineData(123, InstallResult.Failed, InstallResult.Failed, InstallResult.Failed)]
    public async Task ExitCodes_MapForAllOperations(
        int exitCode,
        InstallResult installExpected,
        InstallResult updateExpected,
        InstallResult checkExpected)
    {
        var runner = new FakeRunner { ExitCode = exitCode };
        var installer = NewInstaller(runner);

        Assert.Equal(installExpected, await installer.InstallAsync(Id, CancellationToken.None));
        Assert.Equal(updateExpected, await installer.UpdateAsync(Id, CancellationToken.None));
        Assert.Equal(checkExpected, await installer.CheckForUpdateAsync(Id, CancellationToken.None));
    }

    [Fact]
    public async Task MissingWinget_ReturnsInstallerMissingWithoutRunning()
    {
        var runner = new FakeRunner();
        var installer = NewInstaller(runner, exists: false);

        Assert.Equal(InstallResult.InstallerMissing, await installer.InstallAsync(Id, CancellationToken.None));
        Assert.Equal(InstallResult.InstallerMissing, await installer.UpdateAsync(Id, CancellationToken.None));
        Assert.Equal(InstallResult.InstallerMissing, await installer.CheckForUpdateAsync(Id, CancellationToken.None));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task RunnerException_ReturnsFailed()
    {
        var runner = new FakeRunner { Exception = new InvalidOperationException() };
        var installer = NewInstaller(runner);

        Assert.Equal(InstallResult.Failed, await installer.InstallAsync(Id, CancellationToken.None));
        Assert.Equal(InstallResult.Failed, await installer.UpdateAsync(Id, CancellationToken.None));
        Assert.Equal(InstallResult.Failed, await installer.CheckForUpdateAsync(Id, CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyId_ThrowsWithoutRunning(string id)
    {
        var runner = new FakeRunner();
        var installer = NewInstaller(runner);

        await Assert.ThrowsAsync<ArgumentException>(() => installer.InstallAsync(id, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.UpdateAsync(id, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => installer.CheckForUpdateAsync(id, CancellationToken.None));
        Assert.Empty(runner.Calls);
    }

    [Theory]
    [InlineData("http://x")]
    [InlineData("file:///c:/x")]
    [InlineData("cmd.exe")]
    public void Open_RejectsUnapprovedAddress(string address)
    {
        var runner = new SystemProgramRunner();

        Assert.Throws<ArgumentException>(() => runner.Open(address));
    }

    [Fact]
    public async Task RunAsync_RejectsRelativePath()
    {
        var runner = new SystemProgramRunner();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            runner.RunAsync("winget.exe", [], CancellationToken.None));
    }

    private static WingetInstaller NewInstaller(FakeRunner runner, bool exists = true) =>
        new(runner, new FakeFiles { Exists = exists }, WingetPath);

    private static void AssertCall(RunCall call, string[] expectedArguments)
    {
        Assert.Equal(WingetPath, call.Path);
        Assert.Equal(expectedArguments, call.Arguments);
    }

    private sealed record RunCall(string Path, string[] Arguments);

    private sealed class FakeRunner : IProgramRunner
    {
        public List<RunCall> Calls { get; } = [];

        public int ExitCode { get; init; }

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

            return Task.FromResult(ExitCode);
        }

        public void Open(string address) => throw new InvalidOperationException("Open must not be called.");
    }

    private sealed class FakeFiles : IFileSystemReader
    {
        public bool Exists { get; init; } = true;

        public bool FileExists(string path) => Exists;

        public string? ReadAllText(string path) => null;

        public string? GetFileVersion(string path) => null;
    }
}
