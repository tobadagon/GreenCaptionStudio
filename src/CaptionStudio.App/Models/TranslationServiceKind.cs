namespace CaptionStudio.App.Models;

/// <summary>
/// Which translation service one worker's settings card is configured for.
/// The choice is stored in the configuration file; the API key lives only in
/// the encrypted secret store, under a per-service name.
/// </summary>
public enum TranslationServiceKind
{
    /// <summary>
    /// An OpenAI-compatible chat model on this computer or online
    /// (for example Ollama or LM Studio). The default.
    /// </summary>
    AiModel = 0,

    /// <summary>
    /// Google Cloud Translation Basic (v2), using the user's own API key.
    /// </summary>
    Google = 1,

    /// <summary>
    /// Google's free, undocumented translate endpoint. No key, no account. The address can change or be
    /// limited at any time, so the app treats it as best-effort.
    /// </summary>
    GoogleFree = 2,
}