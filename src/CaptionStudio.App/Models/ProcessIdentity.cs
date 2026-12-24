namespace CaptionStudio.App.Models;

/// <summary>
/// What the system reports about one running process: its PID, its start time
/// (UTC) and its executable path. Together these three values identify a
/// process instance; a PID alone does not, because Windows reuses PIDs.
///
/// A null start time or executable path means the value could not be read. It
/// never means "matches anything": callers must treat an unreadable value as
/// unknown and refuse to act on it.
/// </summary>
/// <param name="ProcessId">The process identifier.</param>
/// <param name="StartTimeUtc">When the process started (UTC), or null if it could not be read.</param>
/// <param name="ExecutablePath">The full executable path, or null if it could not be read.</param>
public sealed record ProcessIdentity(int ProcessId, DateTime? StartTimeUtc, string? ExecutablePath);