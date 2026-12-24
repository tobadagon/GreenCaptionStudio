using System.ComponentModel;
using System.Diagnostics;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Processes;

/// <summary>
/// Terminates a real process through <see cref="Process"/>, but only after
/// re-reading its identity and comparing it with the expected one. This is the
/// only file in src/ that may call <see cref="Process.Kill"/>.
/// </summary>
public sealed class SystemProcessTerminator : IProcessTerminator
{
    /// <inheritdoc/>
    public TerminationOutcome Terminate(ProcessIdentity expected)
    {
        ArgumentNullException.ThrowIfNull(expected);

        Process process;
        try
        {
            process = Process.GetProcessById(expected.ProcessId);
        }
        catch (ArgumentException)
        {
            // No process with this PID any more.
            return TerminationOutcome.AlreadyExited;
        }

        using (process)
        {
            // Read the SafeHandle FIRST, before any identity check: while this
            // handle is open, Windows cannot reuse the PID, so the identity
            // read below cannot be fooled by the PID being recycled to a
            // different process.
            try
            {
                _ = process.SafeHandle;
            }
            catch (InvalidOperationException)
            {
                // The process exited just before the handle could be read.
                return TerminationOutcome.AlreadyExited;
            }
            catch (Win32Exception)
            {
                // Could not even open a handle to the process.
                return TerminationOutcome.Failed;
            }

            var actual = SystemProcessProbe.Read(process);
            if (actual is null)
            {
                // The process exited while its identity was being read.
                return TerminationOutcome.AlreadyExited;
            }

            // The PID must still belong to exactly the process we expected:
            // an unreadable or differing start time or path means the PID was
            // reused (or the identity is unknown), so kill nothing.
            if (expected.StartTimeUtc is null
                || actual.StartTimeUtc is null
                || expected.StartTimeUtc != actual.StartTimeUtc
                || string.IsNullOrWhiteSpace(expected.ExecutablePath)
                || string.IsNullOrWhiteSpace(actual.ExecutablePath)
                || !string.Equals(actual.ExecutablePath, expected.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return TerminationOutcome.IdentityChanged;
            }

            try
            {
                process.Kill(entireProcessTree: false);
                return process.WaitForExit(5000)
                    ? TerminationOutcome.Exited
                    : TerminationOutcome.StillRunning;
            }
            catch (InvalidOperationException)
            {
                // The process exited between the identity check and the kill.
                return TerminationOutcome.AlreadyExited;
            }
            catch (Win32Exception)
            {
                // The kill was denied or otherwise failed.
                return TerminationOutcome.Failed;
            }
        }
    }
}