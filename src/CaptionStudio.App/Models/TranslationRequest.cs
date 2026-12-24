namespace CaptionStudio.App.Models;

/// <summary>
/// One earlier exchange already translated in the session, offered to the
/// translation provider as context so recurring terms stay consistent.
/// </summary>
/// <param name="Source">The original caption text in the source language.</param>
/// <param name="Translation">The translation already produced for that text.</param>
public sealed record TranslationContextItem(string Source, string Translation);

/// <summary>
/// One request to translate a caption text. The context list carries earlier
/// exchanges (may be empty); the languages are display names such as
/// "English" or "Spanish".
/// </summary>
/// <param name="Text">The caption text to translate.</param>
/// <param name="SourceLanguage">The language the text is in.</param>
/// <param name="TargetLanguage">The language to translate into.</param>
/// <param name="Context">Earlier source/translation pairs, oldest first.</param>
public sealed record TranslationRequest(
    string Text,
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyList<TranslationContextItem> Context);

/// <summary>
/// The outcome of a translation request. Failures carry only a short plain
/// sentence; they never include the API key, the caption text or the
/// response body.
/// </summary>
/// <param name="IsSuccess">True when a translation was produced.</param>
/// <param name="Text">The translated text, or null when the request failed.</param>
/// <param name="Error">A short plain sentence describing the failure, or null on success.</param>
public sealed record TranslationResult(bool IsSuccess, string? Text, string? Error)
{
    /// <summary>Creates a successful result with the translated text.</summary>
    /// <param name="text">The translated text.</param>
    /// <returns>A successful result.</returns>
    public static TranslationResult Ok(string text) => new(true, text, null);

    /// <summary>Creates a failed result with a short plain error sentence.</summary>
    /// <param name="error">The error sentence; must not contain secrets or caption text.</param>
    /// <returns>A failed result.</returns>
    public static TranslationResult Fail(string error) => new(false, null, error);
}