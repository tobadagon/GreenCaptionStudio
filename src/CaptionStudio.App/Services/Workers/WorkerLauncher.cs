using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Workers;

/// <summary>Starts the caption worker on the host or in a named sandbox.</summary>
public sealed class WorkerLauncher
{
    private const string InvalidSandboxNameMessage = "The sandbox name is not valid.";
    private const string HostStartFailureMessage = "The caption helper could not be started.";
    private const string SandboxStartFailureMessage = "The sandbox could not be started.";

    private readonly IProcessStarter _starter;
    private readonly string _appPath;
    private readonly string _workerId;
    private readonly string _language;
    private readonly string? _sandboxieStartPath;
    private readonly string? _sandboxName;

    /// <summary>Creates a launcher for one worker.</summary>
    /// <param name="starter">The process starter used for the launch.</param>
    /// <param name="appPath">The fully qualified path of the application executable.</param>
    /// <param name="workerId">The stable worker identifier.</param>
    /// <param name="language">The Live Captions language tag.</param>
    /// <param name="sandboxieStartPath">The Sandboxie Start executable, or null for a host launch.</param>
    /// <param name="sandboxName">The user-selected sandbox name, or null for a host launch.</param>
    /// <exception cref="ArgumentException">Only one of the two sandbox values was supplied.</exception>
    public WorkerLauncher(
        IProcessStarter starter,
        string appPath,
        string workerId,
        string language,
        string? sandboxieStartPath,
        string? sandboxName)
    {
        ArgumentNullException.ThrowIfNull(starter);
        ArgumentNullException.ThrowIfNull(appPath);
        ArgumentNullException.ThrowIfNull(workerId);
        ArgumentNullException.ThrowIfNull(language);
        if ((sandboxieStartPath is null) != (sandboxName is null))
        {
            throw new ArgumentException(
                "The Sandboxie start path and sandbox name must be supplied together.",
                nameof(sandboxName));
        }

        _starter = starter;
        _appPath = appPath;
        _workerId = workerId;
        _language = language;
        _sandboxieStartPath = sandboxieStartPath;
        _sandboxName = sandboxName;
    }

    /// <summary>Starts one worker with its loopback endpoint and one-time token.</summary>
    /// <param name="launch">The loopback port and token for this launch.</param>
    /// <param name="cancellationToken">Cancellation requested before the start operation.</param>
    /// <exception cref="WorkerLaunchException">The launch could not be started safely.</exception>
    public Task LaunchAsync(WorkerLaunch launch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(launch);
        bool sandboxed = _sandboxName is not null;
        if (sandboxed && !IsValidSandboxName(_sandboxName))
        {
            throw new WorkerLaunchException(InvalidSandboxNameMessage);
        }

        cancellationToken.ThrowIfCancellationRequested();

        string path = sandboxed ? _sandboxieStartPath! : _appPath;
        string[] workerArguments = new WorkerArguments(
            _workerId,
            launch.Port,
            launch.Token,
            _language,
            sandboxed).ToArguments();
        IReadOnlyList<string> arguments = workerArguments;
        if (sandboxed)
        {
            var sandboxArguments = new List<string>
            {
                $"/box:{_sandboxName}",
                "/silent",
                _appPath,
            };
            sandboxArguments.AddRange(workerArguments);
            arguments = sandboxArguments;
        }

        try
        {
            _starter.Start(path, arguments);
        }
        catch (Exception)
        {
            // Starter exceptions can contain executable paths and other launch
            // details. Do not retain either the text or the original exception.
            throw new WorkerLaunchException(sandboxed
                ? SandboxStartFailureMessage
                : HostStartFailureMessage);
        }

        return Task.CompletedTask;
    }

    private static bool IsValidSandboxName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 32)
        {
            return false;
        }

        foreach (char c in name)
        {
            bool valid = (c >= 'a' && c <= 'z')
                         || (c >= 'A' && c <= 'Z')
                         || (c >= '0' && c <= '9')
                         || c == '_';
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }
}
