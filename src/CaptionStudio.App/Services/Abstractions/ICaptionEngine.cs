namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Owns one Live Captions engine process started by a caption worker.
/// </summary>
/// <remarks>
/// Implementations must stop only the process started by <see cref="Start"/>.
/// They must never find or terminate an engine by name.
/// </remarks>
public interface ICaptionEngine
{
    /// <summary>Starts the engine and returns the process id of that process.</summary>
    /// <exception cref="InvalidOperationException">
    /// The engine could not be started; the message is suitable for the user.
    /// </exception>
    int Start();

    /// <summary>Whether the process started by <see cref="Start"/> has exited.</summary>
    bool HasExited { get; }

    /// <summary>
    /// Stops only the process started by <see cref="Start"/>. Does nothing when
    /// there is no such process.
    /// </summary>
    void Stop();
}
