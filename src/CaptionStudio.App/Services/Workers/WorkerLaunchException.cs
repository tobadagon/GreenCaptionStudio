namespace CaptionStudio.App.Services.Workers;

/// <summary>
/// A launch failure whose message is safe to show to the user. Launch details,
/// including paths and the one-time worker token, must not be included.
/// </summary>
public sealed class WorkerLaunchException : InvalidOperationException
{
    /// <summary>Creates a safe, user-facing launch failure.</summary>
    /// <param name="message">A message without launch details.</param>
    public WorkerLaunchException(string message)
        : base(message)
    {
    }
}
