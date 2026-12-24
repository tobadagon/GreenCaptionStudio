using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Processes;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="OwnedProcessLedger"/>: a process can be stopped only
/// if it was admitted against the exact path allow-list and its live identity
/// still matches the stored one. Every test uses private fakes with made-up
/// PIDs and paths; none of them creates <see cref="SystemProcessProbe"/> or
/// <see cref="SystemProcessTerminator"/>, and none touches a real process.
/// </summary>
public class OwnedProcessLedgerTests
{
    private const int Pid = 424242;
    private const string AllowedPath = @"C:\Fake\engine.exe";
    private static readonly DateTime Start = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    /// <summary>When the launch was requested: one tick before <see cref="Start"/>.</summary>
    private static readonly DateTime LaunchRequested = Start.AddTicks(-1);

    private static ProcessIdentity Identity(string? path = AllowedPath, DateTime? start = null) =>
        new(Pid, start ?? Start, path);

    private static (FakeProbe Probe, FakeTerminator Terminator, OwnedProcessLedger Ledger) NewLedger(
        params string[] allowedPaths)
    {
        var probe = new FakeProbe();
        var terminator = new FakeTerminator();
        var ledger = new OwnedProcessLedger(probe, terminator, allowedPaths.Length > 0 ? allowedPaths : [AllowedPath]);
        return (probe, terminator, ledger);
    }

    // ---- constructor: the allow-list is validated and then immutable ----

    [Fact]
    public void Ctor_EmptyAllowList_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            new OwnedProcessLedger(new FakeProbe(), new FakeTerminator(), []));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Ctor_BlankEntry_Throws(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            new OwnedProcessLedger(new FakeProbe(), new FakeTerminator(), [AllowedPath, entry]));
    }

    [Theory]
    [InlineData("engine.exe")]
    [InlineData(@"tools\fake\engine.exe")]
    public void Ctor_RelativePath_Throws(string entry)
    {
        Assert.Throws<ArgumentException>(() =>
            new OwnedProcessLedger(new FakeProbe(), new FakeTerminator(), [AllowedPath, entry]));
    }

    // ---- Admit ----

    [Fact]
    public void Admit_NotRunning_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        // The probe knows nothing about Pid: it is not running.

        Assert.Equal(AdmitResult.RefusedNotRunning, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Equal([Pid], probe.ProbedIds);
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Admit_UnreadableStartTime_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = new ProcessIdentity(Pid, null, AllowedPath);

        Assert.Equal(AdmitResult.RefusedIdentityUnreadable, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Admit_UnreadablePath_IsRefused(string? path)
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(path);

        Assert.Equal(AdmitResult.RefusedIdentityUnreadable, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Theory]
    [InlineData(@"C:\FakeOther\engine.exe")] // same file name, different folder
    [InlineData(@"C:\Fake\engine.exe --flag")] // allowed path with extra text at the end
    [InlineData(@"C:\Fake\other.exe")]
    public void Admit_PathNotExactlyOnAllowList_IsRefused(string path)
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(path);

        Assert.Equal(AdmitResult.RefusedPathNotAllowed, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Admit_ExactMatch_IsAdmittedAndStored()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();

        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // The entry is stored: stopping the same identity now reaches the terminator.
        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    [Fact]
    public void Admit_PathComparison_IgnoresCase()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(@"c:\FAKE\Engine.exe");

        // Admitted: the allow-list match ignores case.
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    // ---- Admit: the launch-time check ----

    [Fact]
    public void Admit_StartedWellBeforeLaunch_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(start: LaunchRequested.AddHours(-1));

        Assert.Equal(AdmitResult.RefusedStartedBeforeLaunch, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Admit_StartedExactlyAtToleranceLimit_IsAdmitted()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(start: LaunchRequested - OwnedProcessLedger.LaunchClockTolerance);

        // Exactly at the limit is not "before" the launch: admitted.
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Admit_StartedOneTickOlderThanTolerance_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(
            start: LaunchRequested - OwnedProcessLedger.LaunchClockTolerance - TimeSpan.FromTicks(1));

        Assert.Equal(AdmitResult.RefusedStartedBeforeLaunch, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Admit_StartedAfterLaunch_IsAdmitted()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(start: LaunchRequested.AddSeconds(1));

        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));
        Assert.Empty(terminator.Calls);
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void Admit_LaunchTimeNotUtc_Throws(DateTimeKind kind)
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();

        var launch = new DateTime(2026, 1, 2, 3, 4, 5, kind);
        Assert.Throws<ArgumentException>(() => ledger.Admit(Pid, "worker", launch));
        Assert.Empty(terminator.Calls);
    }

    // ---- Stop: every refusal returns before the terminator is called ----

    [Fact]
    public void Stop_PidNotInLedger_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();

        Assert.Equal(StopResult.RefusedNotInLedger, ledger.Stop(Pid));
        Assert.Empty(probe.ProbedIds); // refused before probing
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Stop_ProcessGone_IsAlreadyExited()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);
        probe.Results[Pid] = null; // exited between admit and stop

        Assert.Equal(StopResult.AlreadyExited, ledger.Stop(Pid));
        Assert.Empty(terminator.Calls);
    }

    [Theory]
    [InlineData(false, null)]  // start time unreadable, path fine
    [InlineData(true, null)]   // path null
    [InlineData(true, "")]     // path empty
    [InlineData(true, "   ")]  // path whitespace
    public void Stop_IdentityUnreadableAtStop_IsRefused(bool startReadable, string? path)
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);

        // At stop time the identity can no longer be read completely.
        probe.Results[Pid] = new ProcessIdentity(Pid, startReadable ? Start : null, path);

        Assert.Equal(StopResult.RefusedIdentityUnreadable, ledger.Stop(Pid));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Stop_StartTimeDiffersByOneTick_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);
        probe.Results[Pid] = Identity(start: Start.AddTicks(1));

        Assert.Equal(StopResult.RefusedStartTimeMismatch, ledger.Stop(Pid));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Stop_PathDiffers_IsRefused()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);
        probe.Results[Pid] = Identity(@"C:\Fake\other.exe");

        Assert.Equal(StopResult.RefusedPathMismatch, ledger.Stop(Pid));
        Assert.Empty(terminator.Calls);
    }

    [Fact]
    public void Stop_ExactMatch_StopsOnceWithStoredIdentity()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);

        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    [Theory]
    [InlineData(TerminationOutcome.Exited, StopResult.Stopped)]
    [InlineData(TerminationOutcome.AlreadyExited, StopResult.AlreadyExited)]
    [InlineData(TerminationOutcome.IdentityChanged, StopResult.RefusedIdentityChanged)]
    [InlineData(TerminationOutcome.Failed, StopResult.Failed)]
    [InlineData(TerminationOutcome.StillRunning, StopResult.StillRunning)]
    public void Stop_MapsEveryTerminatorOutcome(TerminationOutcome outcome, StopResult expected)
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        ledger.Admit(Pid, "worker", LaunchRequested);
        terminator.NextOutcome = outcome;

        Assert.Equal(expected, ledger.Stop(Pid));
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    [Fact]
    public void Stop_PathComparison_IgnoresCase()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity(); // stored with the normal-case path
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // The live path now differs from the stored one only in case.
        probe.Results[Pid] = Identity(@"c:\FAKE\Engine.exe");

        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));

        // The terminator got the STORED identity, not the mixed-case one.
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    // ---- re-admit ----

    [Fact]
    public void ReAdmit_Refused_KeepsTheOldEntry()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // A refused re-admit (path no longer allowed) must not touch the entry.
        probe.Results[Pid] = Identity(@"C:\FakeOther\engine.exe");
        Assert.Equal(AdmitResult.RefusedPathNotAllowed, ledger.Admit(Pid, "worker", LaunchRequested));

        // The old entry is still there: stopping the original identity works.
        probe.Results[Pid] = Identity();
        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    [Fact]
    public void ReAdmit_Accepted_ReplacesTheEntry()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // A new instance of the same path (different start time) is admitted.
        var newStart = Start.AddTicks(1);
        probe.Results[Pid] = Identity(start: newStart);
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // Stop uses the REPLACED identity, not the old one.
        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));
        Assert.Equal(Identity(start: newStart), Assert.Single(terminator.Calls));
    }

    [Fact]
    public void ReAdmit_RefusedStartedBeforeLaunch_KeepsTheOldEntry()
    {
        var (probe, terminator, ledger) = NewLedger();
        probe.Results[Pid] = Identity();
        Assert.Equal(AdmitResult.Admitted, ledger.Admit(Pid, "worker", LaunchRequested));

        // The same PID now looks like a process that was already running an
        // hour before the launch was requested.
        probe.Results[Pid] = Identity(start: LaunchRequested.AddHours(-1));
        Assert.Equal(AdmitResult.RefusedStartedBeforeLaunch, ledger.Admit(Pid, "worker", LaunchRequested));

        // The old entry is still there: stopping the original identity works.
        probe.Results[Pid] = Identity();
        Assert.Equal(StopResult.Stopped, ledger.Stop(Pid));
        Assert.Equal(Identity(), Assert.Single(terminator.Calls));
    }

    /// <summary>Returns canned identities per PID; unknown PIDs are "not running".</summary>
    private sealed class FakeProbe : IProcessProbe
    {
        public Dictionary<int, ProcessIdentity?> Results { get; } = new();
        public List<int> ProbedIds { get; } = new();

        public ProcessIdentity? TryGet(int processId)
        {
            ProbedIds.Add(processId);
            return Results.TryGetValue(processId, out var identity) ? identity : null;
        }
    }

    /// <summary>Records every call and returns a canned outcome.</summary>
    private sealed class FakeTerminator : IProcessTerminator
    {
        public List<ProcessIdentity> Calls { get; } = new();
        public TerminationOutcome NextOutcome { get; set; } = TerminationOutcome.Exited;

        public TerminationOutcome Terminate(ProcessIdentity expected)
        {
            Calls.Add(expected);
            return NextOutcome;
        }
    }
}