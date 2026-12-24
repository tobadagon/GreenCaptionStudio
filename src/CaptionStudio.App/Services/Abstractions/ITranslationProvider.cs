using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// A pluggable translation backend. Implementations translate one caption
/// text at a time and must never throw for expected failures (network,
/// status codes, unreadable replies); those come back as
/// <see cref="TranslationResult.Fail"/>. Caller cancellation is the only
/// exception: implementations propagate it.
/// </summary>
public interface ITranslationProvider
{
    /// <summary>
    /// Translates <paramref name="request"/>, using <see cref="TranslationRequest.Context"/>
    /// to keep earlier terms consistent.
    /// </summary>
    /// <param name="request">The text and languages to translate, plus prior context.</param>
    /// <param name="cancellationToken">
    /// Cancels the request. If this token is cancelled the provider throws
    /// <see cref="OperationCanceledException"/>; its own internal timeout
    /// instead yields a failed result.
    /// </param>
    /// <returns>The translation, or a short plain failure sentence.</returns>
    Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}