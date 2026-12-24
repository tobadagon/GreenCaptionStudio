using System.IO;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Processes;

/// <summary>
/// The outcome of <see cref="OwnedProcessLedger.Admit"/>.
/// </summary>
public enum AdmitResult
{
    /// <summary>The process passed every check and its identity was stored.</summary>
    Admitted,

    /// <summary>Refused: no process with that PID is running.</summary>
    RefusedNotRunning,

    /// <summary>Refused: the process's start time or executable path could not be read.</summary>
    RefusedIdentityUnreadable,

    /// <summary>Refused: the process's executable path is not on the allow-list.</summary>
    RefusedPathNotAllowed,

    /// <summary>Refused: the process started before the launch was requested, beyond <see cref="OwnedProcessLedger.LaunchClockTolerance"/>.</summary>
    RefusedStartedBeforeLaunch,
}

/// <summary>
/// The outcome of <see cref="OwnedProcessLedger.Stop"/>.
/// </summary>
public enum StopResult
{
    /// <summary>The process was terminated and has exited.</summary>
    Stopped,

    /// <summary>The process had already exited; nothing was terminated.</summary>
    AlreadyExited,

    /// <summary>Refused: the PID is not in the ledger.</summary>
    RefusedNotInLedger,

    /// <summary>Refused: the process's start time or executable path could not be read.</summary>
    RefusedIdentityUnreadable,

    /// <summary>Refused: the process's start time differs from the stored one (PID reused?).</summary>
    RefusedStartTimeMismatch,

    /// <summary>Refused: the process's executable path differs from the stored one.</summary>
    RefusedPathMismatch,

    /// <summary>The terminator ran and re-checked the identity, but the process no longer matches the stored identity (the PID was probably reused), so it terminated nothing.</summary>
    RefusedIdentityChanged,

    /// <summary>The termination request failed (for example, access denied).</summary>
    Failed,

    /// <summary>The process is still running after the termination request.</summary>
    StillRunning,
}

/// <summary>
/// The ownership ledger: the only way the app may ever stop a process. A
/// process can be stopped only if it was admitted against an exact path
/// allow-list AND its PID, start time and executable path still match the
/// stored identity when <see cref="Stop"/> runs. There is no stop-by-name, no
/// stop-all and no public way to change entries; when in doubt, the ledger
/// refuses.
///
/// Safety note: the allow-list proves only the path, and the launch-time check
/// only narrows the window of doubt. Neither proves who owns the process, so
/// callers must admit only a process they started themselves.
/// </summary>
public sealed class OwnedProcessLedger
{
    private readonly IProcessProbe _probe;
    private readonly IProcessTerminator _terminator;
    private readonly string[] _allowedPaths;
    private readonly Dictionary<int, Entry> _entries = new();
    private readonly object _gate = new();

    /// <summary>
    /// Windows stamps process start times from a coarser clock (about 16 ms
    /// steps) than DateTime.UtcNow, so a process we just started can look
    /// slightly older than the request.
    /// </summary>
    public static readonly TimeSpan LaunchClockTolerance = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Creates a ledger over a copied, immutable allow-list of fully qualified
    /// executable paths.
    /// </summary>
    /// <param name="probe">Reads live process identities.</param>
    /// <param name="terminator">Terminates a process only after re-verifying its identity.</param>
    /// <param name="allowedPaths">
    /// Exact executable paths that may be admitted. The list is copied and
    /// validated here; there is no way to change it afterwards.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The allow-list is empty, or an entry is blank or not a fully qualified path.
    /// </exception>
    public OwnedProcessLedger(IProcessProbe probe, IProcessTerminator terminator, IEnumerable<string> allowedPaths)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(terminator);
        ArgumentNullException.ThrowIfNull(allowedPaths);

        var paths = allowedPaths.ToArray();
        if (paths.Length == 0)
        {
            throw new ArgumentException("The allow-list must not be empty.", nameof(allowedPaths));
        }

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            {
                throw new ArgumentException(
                    $"Allow-list entry '{path}' is blank or not a fully qualified path.",
                    nameof(allowedPaths));
            }
        }

        _probe = probe;
        _terminator = terminator;
        _allowedPaths = paths;
    }

    /// <summary>
    /// Admits a running process to the ledger after checking that its
    /// executable path is exactly on the allow-list and that its start time
    /// is not before the launch was requested (beyond
    /// <see cref="LaunchClockTolerance"/>). Admitting a PID that is already
    /// in the ledger replaces its entry, but only after the same checks; a
    /// refused admit never changes an existing entry.
    ///
    /// Take the launch time immediately before starting the process. This
    /// check narrows the gap but cannot prove ownership, so callers must
    /// still pass only a PID they got from their own launch.
    /// </summary>
    /// <param name="processId">The PID of the process to admit.</param>
    /// <param name="role">What the process is for, stored with the entry for later reference.</param>
    /// <param name="launchRequestedUtc">
    /// When the launch was requested, in UTC; take it immediately before
    /// starting the process.
    /// </param>
    /// <returns>Why the admit was accepted or refused; see <see cref="AdmitResult"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="launchRequestedUtc"/> is not in UTC.
    /// </exception>
    public AdmitResult Admit(int processId, string role, DateTime launchRequestedUtc)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (launchRequestedUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "The launch request time must be in UTC.",
                nameof(launchRequestedUtc));
        }

        var identity = _probe.TryGet(processId);
        if (identity is null)
        {
            return AdmitResult.RefusedNotRunning;
        }

        if (identity.StartTimeUtc is null || string.IsNullOrWhiteSpace(identity.ExecutablePath))
        {
            return AdmitResult.RefusedIdentityUnreadable;
        }

        if (!IsAllowed(identity.ExecutablePath))
        {
            return AdmitResult.RefusedPathNotAllowed;
        }

        if (identity.StartTimeUtc < launchRequestedUtc - LaunchClockTolerance)
        {
            return AdmitResult.RefusedStartedBeforeLaunch;
        }

        // Only a fully accepted admit touches the dictionary, so a refusal can
        // never change or remove an existing entry.
        lock (_gate)
        {
            _entries[processId] = new Entry(role, identity);
        }

        return AdmitResult.Admitted;
    }

    /// <summary>
    /// Stops the process with the given PID, but only if it is in the ledger
    /// and the live process still matches the stored identity exactly (start
    /// time equal, executable path equal ignoring case). This is the only
    /// stop method; every refusal returns before the terminator is called.
    /// </summary>
    /// <param name="processId">The PID to stop.</param>
    /// <returns>What happened; see <see cref="StopResult"/>.</returns>
    public StopResult Stop(int processId)
    {
        ProcessIdentity expected;
        lock (_gate)
        {
            if (!_entries.TryGetValue(processId, out var entry))
            {
                return StopResult.RefusedNotInLedger;
            }

            expected = entry.Identity;
        }

        // Re-probe outside the lock, then verify the live identity against the
        // stored one before the terminator is allowed to run.
        var actual = _probe.TryGet(processId);
        if (actual is null)
        {
            return StopResult.AlreadyExited;
        }

        if (actual.StartTimeUtc is null || string.IsNullOrWhiteSpace(actual.ExecutablePath))
        {
            return StopResult.RefusedIdentityUnreadable;
        }

        if (actual.StartTimeUtc != expected.StartTimeUtc)
        {
            return StopResult.RefusedStartTimeMismatch;
        }

        if (!string.Equals(actual.ExecutablePath, expected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            return StopResult.RefusedPathMismatch;
        }

        return _terminator.Terminate(expected) switch
        {
            TerminationOutcome.Exited => StopResult.Stopped,
            TerminationOutcome.AlreadyExited => StopResult.AlreadyExited,
            TerminationOutcome.IdentityChanged => StopResult.RefusedIdentityChanged,
            TerminationOutcome.Failed => StopResult.Failed,
            TerminationOutcome.StillRunning => StopResult.StillRunning,
            _ => throw new InvalidOperationException("Unknown termination outcome."),
        };
    }

    private bool IsAllowed(string executablePath)
    {
        foreach (var allowed in _allowedPaths)
        {
            if (string.Equals(executablePath, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Entry(string Role, ProcessIdentity Identity);
}