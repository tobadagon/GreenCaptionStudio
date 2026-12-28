namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// A translation provider that can load its model without translating text.
/// Implementations ignore expected preload failures; caller cancellation is
/// the only exception that propagates.
/// </summary>
public interface IPreloadableProvider
{
    /// <summary>Loads the model so the first translation does not have to wait for it.</summary>
    /// <param name="cancellationToken">Cancels the preload.</param>
    /// <returns>A task that completes when the preload attempt has ended.</returns>
    Task PreloadAsync(CancellationToken cancellationToken);
}
