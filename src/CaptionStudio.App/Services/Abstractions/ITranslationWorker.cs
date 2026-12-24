using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// One independent translation worker driving the Windows Live Captions
/// pipeline for a single language direction.
///
/// Integration constraints (see README.md):
/// - Windows Live Captions remains the recognition engine for both directions;
///   this contract never re-implements or replaces speech recognition.
/// - A worker owns only the processes it started and explicitly tracks
///   (by handle/PID). Stopping a worker must never terminate processes by
///   name, so independent instances — in particular any Sandboxie-Plus
///   sandboxed instance — are never affected.
/// - The original Live Captions Translator obtains captions through Windows
///   UI Automation and holds internal static translation state; this contract
///   deliberately does not assume any external API on its executable. The
///   caption-delivery mechanism is decided only after the integration-phase
///   source review.
/// </summary>
public interface ITranslationWorker : IAsyncDisposable
{
    /// <summary>The configuration (including launch profile) this worker was created from.</summary>
    WorkerConfiguration Configuration { get; }

    /// <summary>Current lifecycle state.</summary>
    ServiceState State { get; }

    event EventHandler<CaptionReceivedEventArgs>? CaptionReceived;

    event EventHandler<WorkerStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Starts the worker. A worker whose <see cref="LaunchProfile"/> is
    /// <see cref="LaunchProfile.Sandboxed"/> cannot start until its
    /// <see cref="WorkerConfiguration.SandboxName"/> is set (null means the
    /// sandbox has not been chosen yet).
    /// </summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}