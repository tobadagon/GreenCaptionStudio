using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Reads the identity (PID, start time, executable path) of a process without
/// affecting it in any way. Implementations must never start, stop or change
/// the process they probe.
/// </summary>
public interface IProcessProbe
{
    /// <summary>
    /// Reads the identity of the process with the given PID.
    /// </summary>
    /// <param name="processId">The PID to probe.</param>
    /// <returns>
    /// The identity that was read, or null when no process with that PID is
    /// running (or has just exited). A null result never means "identity
    /// unknown but running"; unreadable start time or path are reported as
    /// null members of the returned <see cref="ProcessIdentity"/>.
    /// </returns>
    ProcessIdentity? TryGet(int processId);
}