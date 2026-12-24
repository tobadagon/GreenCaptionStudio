using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// The outcome of one request to terminate a process.
/// </summary>
public enum TerminationOutcome
{
    /// <summary>The process was terminated and has exited.</summary>
    Exited,

    /// <summary>The process had already exited before the request took effect.</summary>
    AlreadyExited,

    /// <summary>
    /// The process now occupying the PID no longer matches the expected
    /// identity, so nothing was terminated (the PID was probably reused).
    /// </summary>
    IdentityChanged,

    /// <summary>The termination request failed (for example, access denied).</summary>
    Failed,

    /// <summary>The process is still running after the termination request.</summary>
    StillRunning,
}

/// <summary>
/// Terminates a process, but only after re-verifying that the live process
/// still matches the expected identity. This is the only abstraction the app
/// uses to end a process, and it is reached exclusively through the owned
/// process ledger; there is no way to terminate a process by name.
/// </summary>
public interface IProcessTerminator
{
    /// <summary>
    /// Terminates the process identified by <paramref name="expected"/> if,
    /// and only if, the process at that PID still matches the expected start
    /// time and executable path.
    /// </summary>
    /// <param name="expected">The identity the caller verified before asking.</param>
    /// <returns>What happened; see <see cref="TerminationOutcome"/>.</returns>
    TerminationOutcome Terminate(ProcessIdentity expected);
}