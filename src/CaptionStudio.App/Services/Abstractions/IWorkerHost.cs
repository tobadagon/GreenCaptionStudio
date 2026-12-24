using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Owns and supervises translation worker instances on behalf of the main
/// application, so the user never manages separate worker windows.
///
/// Process-ownership rule (non-negotiable): the host and every worker may
/// only terminate processes that they started and explicitly track (by
/// process handle/PID). Global process termination based on process name is
/// forbidden, because the English → Spanish and Spanish → English workers
/// must be able to run simultaneously as independent instances.
/// </summary>
public interface IWorkerHost
{
    /// <summary>Workers currently owned by this host, keyed by worker id.</summary>
    IReadOnlyDictionary<string, ITranslationWorker> OwnedWorkers { get; }

    /// <summary>Starts a worker for the given configuration and takes ownership of it.</summary>
    Task<ITranslationWorker> StartWorkerAsync(WorkerConfiguration configuration, CancellationToken cancellationToken = default);

    /// <summary>Stops the worker with the given id. Only processes owned by this host are terminated.</summary>
    Task StopWorkerAsync(string workerId, CancellationToken cancellationToken = default);

    /// <summary>Stops every worker owned by this host.</summary>
    Task StopAllAsync(CancellationToken cancellationToken = default);
}