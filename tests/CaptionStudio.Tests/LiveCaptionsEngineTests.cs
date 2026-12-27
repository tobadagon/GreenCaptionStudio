using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Processes;
using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Fake-only tests for the Live Captions ownership and language rules. No real
/// process, window, registry, or Sandboxie operation is performed.
/// </summary>
public class LiveCaptionsEngineTests
{
    private const int Pid = 424242;
    private const string EnginePath = @"C:\Fake\LiveCaptions.exe";
    private const string English = "en-US";
    private const string StartFailureMessage = "Live Captions could not be started.";
    private const string AdmissionFailureMessage =
        "Live Captions opened but could not be checked. Close it, then press Start again.";
    private static readonly DateTimeOffset Now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static ProcessIdentity Identity(DateTime? start = null, string? path = EnginePath) =>
        new(Pid, start ?? Now.UtcDateTime, path);

    [Fact]
    public void Start_SandboxMismatch_ThrowsBeforeAnySideEffect()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: false);

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal("The caption worker is not running where it should.", ex.Message);
        AssertNothingStarted(f);
        Assert.Empty(f.Windows.ProcessIds);
        Assert.Equal(0, f.Languages.ReadCount);
        Assert.Empty(f.Languages.Writes);
    }

    [Fact]
    public void Start_ExistingWindowOutsideSandbox_ThrowsBeforeLanguageOrStart()
    {
        var f = new Fixture();
        f.Windows.Window = new FakeCaptionWindow();
        f.Languages.Current = "es-MX"; // Would fail the later language check too.

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal("Live Captions is already open. Close it, then press Start again.", ex.Message);
        AssertNothingStarted(f);
        Assert.Equal(0, f.Languages.ReadCount);
        Assert.Empty(f.Languages.Writes);
    }

    [Theory]
    [InlineData("en-US", "es-MX", "English")]
    [InlineData("es-MX", "en-US", "Spanish")]
    [InlineData("en-US", null, "English")]
    [InlineData("fr-FR", "de-DE", "French")]
    public void Start_LanguageMismatchOutsideSandbox_ThrowsNamedMessageAndNeverWrites(
        string requested,
        string? current,
        string languageName)
    {
        var f = new Fixture(language: requested);
        f.Languages.Current = current;

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(
            $"Live Captions is set to another language. Set it to {languageName} in its settings, then press Start again.",
            ex.Message);
        Assert.Equal(1, f.Languages.ReadCount);
        Assert.Empty(f.Languages.Writes);
        AssertNothingStarted(f);
    }

    [Fact]
    public void Start_LanguageComparison_UsesOnlyPrimarySubtagIgnoringCase()
    {
        var f = new Fixture(language: English);
        f.Languages.Current = "EN-gb";

        Assert.Equal(Pid, f.Engine.Start());

        Assert.Empty(f.Languages.Writes);
        Assert.Single(f.Starter.Calls);
    }

    [Fact]
    public void Start_SandboxSamePrimaryDifferentTag_ReplacesLanguage()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: "es-MX");
        f.Languages.Current = "es-ES";

        Assert.Equal(Pid, f.Engine.Start());

        Assert.Equal(["es-MX"], f.Languages.Writes);
        Assert.Equal(2, f.Languages.ReadCount);
        Assert.Single(f.Starter.Calls);
    }

    [Fact]
    public void Start_SandboxExactLanguageIgnoringCase_WritesNothing()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: English);
        f.Languages.Current = "EN-us";

        Assert.Equal(Pid, f.Engine.Start());

        Assert.Empty(f.Languages.Writes);
        Assert.Equal(1, f.Languages.ReadCount);
        Assert.Single(f.Starter.Calls);
    }

    [Fact]
    public void Start_SandboxSkipsWindowCheckAndSetsLanguage()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: English);
        f.Windows.Window = new FakeCaptionWindow();
        f.Languages.Current = "es-MX";

        Assert.Equal(Pid, f.Engine.Start());

        Assert.Empty(f.Windows.ProcessIds);
        Assert.Equal([English], f.Languages.Writes);
        Assert.Equal(2, f.Languages.ReadCount);
        Assert.Single(f.Starter.Calls);
    }

    [Fact]
    public void Start_SandboxLanguageNotChanged_ThrowsAndStartsNothing()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: English);
        f.Languages.Current = "es-MX";
        f.Languages.ChangeOnWrite = false;

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal("The language of Live Captions in the sandbox could not be set.", ex.Message);
        Assert.Equal([English], f.Languages.Writes);
        Assert.Equal(2, f.Languages.ReadCount);
        AssertNothingStarted(f);
    }

    [Fact]
    public void Start_SandboxLanguageReadBackIsWrong_ThrowsAndStartsNothing()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: English);
        f.Languages.Current = "es-MX";
        f.Languages.WriteResult = _ => "fr-FR";

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal("The language of Live Captions in the sandbox could not be set.", ex.Message);
        Assert.Equal([English], f.Languages.Writes);
        Assert.Equal(2, f.Languages.ReadCount);
        AssertNothingStarted(f);
    }

    [Fact]
    public void Start_LanguageReadFailure_UsesLanguageMessageAndStartsNothing()
    {
        var f = new Fixture();
        f.Languages.ReadException = new InvalidOperationException("private store detail");

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(
            "Live Captions is set to another language. Set it to English in its settings, then press Start again.",
            ex.Message);
        Assert.Empty(f.Languages.Writes);
        AssertNothingStarted(f);
    }

    [Fact]
    public void Start_SandboxLanguageWriteFailure_UsesSandboxMessageAndStartsNothing()
    {
        var f = new Fixture(sandboxed: true, actualSandboxed: true, language: English);
        f.Languages.Current = "es-MX";
        f.Languages.WriteException = new InvalidOperationException("private store detail");

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal("The language of Live Captions in the sandbox could not be set.", ex.Message);
        Assert.Equal([English], f.Languages.Writes);
        AssertNothingStarted(f);
    }

    [Fact]
    public void Start_Success_TakesTimeImmediatelyBeforeStartingWithoutArguments()
    {
        var f = new Fixture();

        Assert.Equal(Pid, f.Engine.Start());

        var call = Assert.Single(f.Starter.Calls);
        Assert.Equal(EnginePath, call.Path);
        Assert.Empty(call.Arguments);
        Assert.Equal(["window", "read", "time", "start", "probe", "probe"], f.Events);
    }

    [Fact]
    public void Start_StarterException_ThrowsGenericMessageWithoutOriginalText()
    {
        var f = new Fixture();
        f.Starter.Exception = new InvalidOperationException("sensitive starter detail");

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(StartFailureMessage, ex.Message);
        Assert.DoesNotContain("sensitive starter detail", ex.Message);
        Assert.Equal(1, f.Time.CallCount);
        Assert.Empty(f.Probe.ProbedIds);
        Assert.Equal(0, f.WaitCount);
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_AdmissionRefused_ThrowsAndNeverStopsTheProcess()
    {
        var f = new Fixture();
        f.Probe.Results[Pid] = Identity(Now.UtcDateTime.AddHours(-1));

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(AdmissionFailureMessage, ex.Message);
        Assert.Single(f.Starter.Calls);
        Assert.Equal(0, f.WaitCount);
        f.Engine.Stop();
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_AdmittedProcessNotRunning_IsRefusedAndNeverStopped()
    {
        var f = new Fixture();
        f.Probe.Results.Remove(Pid);

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(AdmissionFailureMessage, ex.Message);
        Assert.Equal(0, f.WaitCount);
        f.Engine.Stop();
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_IdentityUnreadableTwice_ThenReadable_AdmitsAfterTwoWaits()
    {
        var f = new Fixture();
        f.Probe.QueuedResults.Enqueue(new ProcessIdentity(Pid, null, EnginePath));
        f.Probe.QueuedResults.Enqueue(new ProcessIdentity(Pid, null, EnginePath));

        Assert.Equal(Pid, f.Engine.Start());

        Assert.Single(f.Starter.Calls);
        Assert.Equal(2, f.WaitCount);
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_IdentityAlwaysUnreadable_UsesNewMessageAndNeverStopsProcess()
    {
        var f = new Fixture();
        f.Probe.Results[Pid] = new ProcessIdentity(Pid, null, EnginePath);

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(AdmissionFailureMessage, ex.Message);
        Assert.Equal(40, f.WaitCount);
        Assert.Single(f.Starter.Calls);
        f.Engine.Stop();
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_PathNotAllowed_DoesNotWaitOrStopProcess()
    {
        var f = new Fixture();
        f.Probe.Results[Pid] = Identity(path: @"C:\Fake\Other.exe");

        var ex = Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Equal(AdmissionFailureMessage, ex.Message);
        Assert.Equal(0, f.WaitCount);
        f.Engine.Stop();
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Start_Twice_ThrowsWithoutStartingAnotherProcess()
    {
        var f = new Fixture();
        f.Engine.Start();

        Assert.Throws<InvalidOperationException>(() => f.Engine.Start());

        Assert.Single(f.Starter.Calls);
    }

    [Fact]
    public void HasExited_BeforeAdmission_IsTrueWithoutProbing()
    {
        var f = new Fixture();

        Assert.True(f.Engine.HasExited);
        Assert.Empty(f.Probe.ProbedIds);
    }

    [Fact]
    public void HasExited_SameIdentity_IsFalse()
    {
        var f = new Fixture();
        f.Engine.Start();

        Assert.False(f.Engine.HasExited);
    }

    [Fact]
    public void HasExited_NoProcessWithAdmittedId_IsTrue()
    {
        var f = new Fixture();
        f.Engine.Start();
        f.Probe.Results.Remove(Pid);

        Assert.True(f.Engine.HasExited);
    }

    [Fact]
    public void HasExited_DifferentStartTime_IsTrue()
    {
        var f = new Fixture();
        f.Engine.Start();
        f.Probe.Results[Pid] = Identity(Now.UtcDateTime.AddTicks(1));

        Assert.True(f.Engine.HasExited);
    }

    [Fact]
    public void HasExited_UnreadableStartTime_IsNotExited()
    {
        var f = new Fixture();
        f.Engine.Start();
        f.Probe.Results[Pid] = new ProcessIdentity(Pid, null, EnginePath);

        Assert.False(f.Engine.HasExited);
    }

    [Fact]
    public void Stop_WithoutAdmission_DoesNothing()
    {
        var f = new Fixture();

        f.Engine.Stop();
        f.Engine.Stop();

        Assert.Empty(f.Probe.ProbedIds);
        Assert.Empty(f.Terminator.Calls);
    }

    [Fact]
    public void Stop_AdmittedProcess_UsesLedgerAtMostOnce()
    {
        var f = new Fixture();
        f.Engine.Start();

        f.Engine.Stop();
        f.Engine.Stop();

        Assert.Equal(Identity(), Assert.Single(f.Terminator.Calls));
        Assert.Equal(3, f.Probe.ProbedIds.Count); // Admit, post-admit identity, one Stop.
        Assert.All(f.Probe.ProbedIds, id => Assert.Equal(Pid, id));
    }

    [Fact]
    public void RegistryWrite_NotSandboxed_ThrowsBeforeOpeningAKey()
    {
        var store = new RegistryCaptionLanguageStore(new FakeSandbox(false));

        Assert.Throws<InvalidOperationException>(() => store.Write(English));
    }

    private static void AssertNothingStarted(Fixture f)
    {
        Assert.Empty(f.Starter.Calls);
        Assert.Equal(0, f.Time.CallCount);
        Assert.Empty(f.Probe.ProbedIds);
        Assert.Empty(f.Terminator.Calls);
    }

    private sealed class Fixture
    {
        public Fixture(bool sandboxed = false, bool actualSandboxed = false, string language = English)
        {
            Events = new List<string>();
            Starter = new FakeStarter(Events);
            Probe = new FakeProbe(Events);
            Terminator = new FakeTerminator();
            Ledger = new OwnedProcessLedger(Probe, Terminator, [EnginePath]);
            Windows = new FakeWindows(Events);
            Languages = new FakeLanguages(Events) { Current = language };
            Sandbox = new FakeSandbox(actualSandboxed);
            Time = new FakeTime(Events);
            Probe.Results[Pid] = Identity();
            Engine = new LiveCaptionsEngine(
                EnginePath,
                language,
                sandboxed,
                Starter,
                Probe,
                Ledger,
                Windows,
                Languages,
                Sandbox,
                Time,
                wait: _ => WaitCount++);
        }

        public List<string> Events { get; }
        public FakeStarter Starter { get; }
        public FakeProbe Probe { get; }
        public FakeTerminator Terminator { get; }
        public OwnedProcessLedger Ledger { get; }
        public FakeWindows Windows { get; }
        public FakeLanguages Languages { get; }
        public FakeSandbox Sandbox { get; }
        public FakeTime Time { get; }
        public int WaitCount { get; private set; }
        public LiveCaptionsEngine Engine { get; }
    }

    private sealed class FakeStarter : IProcessStarter
    {
        private readonly List<string> _events;

        public FakeStarter(List<string> events) => _events = events;

        public List<StartCall> Calls { get; } = [];
        public Exception? Exception { get; set; }
        public int NextPid { get; set; } = Pid;

        public int Start(string path, IReadOnlyList<string> arguments)
        {
            _events.Add("start");
            Calls.Add(new StartCall(path, arguments.ToArray()));
            if (Exception is not null)
            {
                throw Exception;
            }

            return NextPid;
        }
    }

    private sealed record StartCall(string Path, string[] Arguments);

    private sealed class FakeProbe : IProcessProbe
    {
        private readonly List<string> _events;

        public FakeProbe(List<string> events) => _events = events;

        public Dictionary<int, ProcessIdentity?> Results { get; } = new();
        public Queue<ProcessIdentity?> QueuedResults { get; } = new();
        public List<int> ProbedIds { get; } = [];
        public Exception? Exception { get; set; }

        public ProcessIdentity? TryGet(int processId)
        {
            _events.Add("probe");
            ProbedIds.Add(processId);
            if (Exception is not null)
            {
                throw Exception;
            }

            if (QueuedResults.Count > 0)
            {
                return QueuedResults.Dequeue();
            }

            return Results.TryGetValue(processId, out var identity) ? identity : null;
        }
    }

    private sealed class FakeTerminator : IProcessTerminator
    {
        public List<ProcessIdentity> Calls { get; } = [];
        public TerminationOutcome NextOutcome { get; set; } = TerminationOutcome.Exited;

        public TerminationOutcome Terminate(ProcessIdentity expected)
        {
            Calls.Add(expected);
            return NextOutcome;
        }
    }

    private sealed class FakeWindows : IUiaWindowSource
    {
        private readonly List<string> _events;

        public FakeWindows(List<string> events) => _events = events;

        public ICaptionWindow? Window { get; set; }
        public List<int?> ProcessIds { get; } = [];

        public ICaptionWindow? FindCaptionWindow(int? processId)
        {
            _events.Add("window");
            ProcessIds.Add(processId);
            return Window;
        }
    }

    private sealed class FakeCaptionWindow : ICaptionWindow
    {
        public CaptionReadResult ReadCaption() =>
            new(CaptionReadStatus.NoCaptionElement, null);
    }

    private sealed class FakeLanguages : ICaptionLanguageStore
    {
        private readonly List<string> _events;

        public FakeLanguages(List<string> events) => _events = events;

        public string? Current { get; set; }
        public bool ChangeOnWrite { get; set; } = true;
        public Func<string, string?>? WriteResult { get; set; }
        public Exception? ReadException { get; set; }
        public Exception? WriteException { get; set; }
        public int ReadCount { get; private set; }
        public List<string> Writes { get; } = [];

        public string? Read()
        {
            _events.Add("read");
            ReadCount++;
            if (ReadException is not null)
            {
                throw ReadException;
            }

            return Current;
        }

        public void Write(string language)
        {
            _events.Add("write");
            Writes.Add(language);
            if (WriteException is not null)
            {
                throw WriteException;
            }

            if (WriteResult is not null)
            {
                Current = WriteResult(language);
            }
            else if (ChangeOnWrite)
            {
                Current = language;
            }
        }
    }

    private sealed class FakeSandbox : ISandboxCheck
    {
        public FakeSandbox(bool isSandboxed) => IsSandboxed = isSandboxed;

        public bool IsSandboxed { get; }
    }

    private sealed class FakeTime : TimeProvider
    {
        private readonly List<string> _events;

        public FakeTime(List<string> events) => _events = events;

        public int CallCount { get; private set; }

        public override DateTimeOffset GetUtcNow()
        {
            _events.Add("time");
            CallCount++;
            return Now;
        }
    }
}
