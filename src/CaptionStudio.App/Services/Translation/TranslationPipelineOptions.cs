namespace CaptionStudio.App.Services.Translation;

/// <summary>
/// Languages and context size for the translation pipeline. The languages
/// are display names such as "English" or "Spanish", sent with every request.
/// </summary>
/// <param name="SourceLanguage">The language the caption text is in.</param>
/// <param name="TargetLanguage">The language to translate into.</param>
/// <param name="ContextSize">
/// How many recent successful source/translation pairs are offered to the
/// provider as context, oldest first. Failed exchanges are never used.
/// Defaults to 4.
/// </param>
public sealed record TranslationPipelineOptions(
    string SourceLanguage,
    string TargetLanguage,
    int ContextSize = 4);