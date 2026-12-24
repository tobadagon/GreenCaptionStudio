using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// A read-only source of raw caption snapshots from the recognition engine.
///
/// Read-only: it sends no input to the engine, and stopping or disposing it
/// only stops observing and never ends any process.
/// </summary>
public interface ICaptionSource : IAsyncDisposable
{
    /// <summary>The caption worker this source observes.</summary>
    string WorkerId { get; }

    /// <summary>Raised only when the engine's visible caption text changes.</summary>
    event EventHandler<CaptionSnapshot>? SnapshotObserved;

    /// <summary>Raised once when the source ended by itself, with a text for the user. Never raised after StopAsync has returned.</summary>
    event EventHandler<string>? Lost;

    /// <summary>Starts observing the engine's captions.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Stops observing the engine's captions. Never ends any process.</summary>
    Task StopAsync(CancellationToken cancellationToken = default);

    /// <summary>Shows or hides the engine's caption windows while observation continues.</summary>
    Task SetEngineHiddenAsync(bool hidden);
}