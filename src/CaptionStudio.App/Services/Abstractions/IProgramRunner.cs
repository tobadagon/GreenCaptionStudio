namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Runs a program and opens approved addresses.</summary>
public interface IProgramRunner
{
    /// <summary>Runs the executable and returns its exit code.</summary>
    Task<int> RunAsync(string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>Opens an approved address.</summary>
    void Open(string address);
}
