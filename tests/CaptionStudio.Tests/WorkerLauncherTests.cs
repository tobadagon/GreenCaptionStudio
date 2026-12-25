using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Fake-only tests for launching a caption worker.</summary>
public class WorkerLauncherTests
{
    private const string AppPath = @"C:\Fake\GreenCaptionStudio.exe";
    private const string SandboxiePath = @"C:\Fake\Sandboxie\Start.exe";
    private const string WorkerId = "worker-1";
    private const string Language = "en-US";
    private const string Token = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task LaunchAsync_Host_UsesExactWorkerArguments()
    {
        var starter = new FakeStarter();
        var launcher = new WorkerLauncher(starter, AppPath, WorkerId, Language, null, null);
        var launch = new WorkerLaunch(12345, Token);

        await launcher.LaunchAsync(launch, CancellationToken.None);

        StartCall call = Assert.Single(starter.Calls);
        Assert.Equal(AppPath, call.Path);
        Assert.Equal(
            new WorkerArguments(WorkerId, launch.Port, Token, Language, Sandboxed: false).ToArguments(),
            call.Arguments);
    }

    [Fact]
    public async Task LaunchAsync_Sandbox_UsesExactSandboxAndWorkerArguments()
    {
        var starter = new FakeStarter();
        var launcher = new WorkerLauncher(
            starter, AppPath, WorkerId, Language, SandboxiePath, "My_Box2");
        var launch = new WorkerLaunch(54321, Token);

        await launcher.LaunchAsync(launch, CancellationToken.None);

        StartCall call = Assert.Single(starter.Calls);
        Assert.Equal(SandboxiePath, call.Path);
        var expected = new List<string> { "/box:My_Box2", "/silent", AppPath };
        expected.AddRange(new WorkerArguments(
            WorkerId, launch.Port, Token, Language, Sandboxed: true).ToArguments());
        Assert.Equal(expected, call.Arguments);
    }

    [Theory]
    [InlineData(SandboxiePath, null)]
    [InlineData(null, "MyBox")]
    public void Constructor_RequiresBothSandboxValues(string? sandboxieStartPath, string? sandboxName)
    {
        var starter = new FakeStarter();

        Assert.Throws<ArgumentException>(() => new WorkerLauncher(
            starter, AppPath, WorkerId, Language, sandboxieStartPath, sandboxName));
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("bad-name")]
    [InlineData("bad/name")]
    [InlineData("é")]
    public async Task LaunchAsync_InvalidSandboxName_ThrowsWithoutStarting(string sandboxName)
    {
        var starter = new FakeStarter();
        var launcher = new WorkerLauncher(
            starter, AppPath, WorkerId, Language, SandboxiePath, sandboxName);

        WorkerLaunchException exception = await Assert.ThrowsAsync<WorkerLaunchException>(
            () => launcher.LaunchAsync(new WorkerLaunch(12345, Token), CancellationToken.None));

        Assert.Equal("The sandbox name is not valid.", exception.Message);
        Assert.Empty(starter.Calls);
    }

    [Fact]
    public async Task LaunchAsync_SandboxNameTooLong_ThrowsWithoutStarting()
    {
        var starter = new FakeStarter();
        var launcher = new WorkerLauncher(
            starter, AppPath, WorkerId, Language, SandboxiePath, new string('a', 33));

        WorkerLaunchException exception = await Assert.ThrowsAsync<WorkerLaunchException>(
            () => launcher.LaunchAsync(new WorkerLaunch(12345, Token), CancellationToken.None));

        Assert.Equal("The sandbox name is not valid.", exception.Message);
        Assert.Empty(starter.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchAsync_StarterFailure_UsesSafeMessageWithoutInnerException(bool sandboxed)
    {
        var starter = new FakeStarter
        {
            Exception = new InvalidOperationException($"sensitive {Token} {AppPath} {SandboxiePath}"),
        };
        string? sandboxieStartPath = sandboxed ? SandboxiePath : null;
        string? sandboxName = sandboxed ? "MyBox" : null;
        var launcher = new WorkerLauncher(
            starter, AppPath, WorkerId, Language, sandboxieStartPath, sandboxName);

        WorkerLaunchException exception = await Assert.ThrowsAsync<WorkerLaunchException>(
            () => launcher.LaunchAsync(new WorkerLaunch(12345, Token), CancellationToken.None));

        Assert.Equal(
            sandboxed
                ? "The sandbox could not be started."
                : "The caption helper could not be started.",
            exception.Message);
        Assert.Null(exception.InnerException);
        Assert.DoesNotContain(Token, exception.Message);
        Assert.DoesNotContain(AppPath, exception.Message);
        Assert.DoesNotContain(SandboxiePath, exception.Message);
        Assert.Single(starter.Calls);
    }

    [Fact]
    public async Task WorkerProgram_InvalidCommandLine_ReturnsTwo()
    {
        int result = await WorkerProgram.RunAsync(["--caption-worker"]);

        Assert.Equal(2, result);
    }

    private sealed record StartCall(string Path, string[] Arguments);

    private sealed class FakeStarter : IProcessStarter
    {
        public List<StartCall> Calls { get; } = [];

        public Exception? Exception { get; init; }

        public int Start(string path, IReadOnlyList<string> arguments)
        {
            Calls.Add(new StartCall(path, arguments.ToArray()));
            if (Exception is not null)
            {
                throw Exception;
            }

            return 1234;
        }
    }
}
