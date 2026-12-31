using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// A translation provider used when original-only captions are requested without
/// a configured translation service. It never sends a request.
/// </summary>
public sealed class UnavailableTranslationProvider : ITranslationProvider
{
    private readonly string _message;

    /// <summary>Creates a provider that reports <paramref name="message"/>.</summary>
    public UnavailableTranslationProvider(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        _message = message;
    }

    /// <inheritdoc/>
    public Task<TranslationResult> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(TranslationResult.Fail(_message));
    }
}
