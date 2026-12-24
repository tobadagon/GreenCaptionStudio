namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Starts a process and returns its identifier. Implementations must not start
/// a process through a shell or otherwise resolve a relative executable path.
/// </summary>
public interface IProcessStarter
{
    /// <summary>Starts the executable at <paramref name="path"/>.</summary>
    /// <param name="path">The fully qualified path of the executable.</param>
    /// <param name="arguments">The arguments to pass to the executable.</param>
    /// <returns>The process identifier returned by the operating system.</returns>
    int Start(string path, IReadOnlyList<string> arguments);
}
