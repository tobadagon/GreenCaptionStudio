namespace CaptionStudio.App.Models;

/// <summary>
/// Caption translation direction. The two translation directions are always
/// independent workers; Windows Live Captions remains the recognition engine
/// for both of them.
/// </summary>
public enum TranslationDirection
{
    /// <summary>Not a translation direction; kept because saved files may contain it.</summary>
    None,

    /// <summary>English source captions translated to Spanish.</summary>
    EnglishToSpanish,

    /// <summary>Spanish source captions translated to English.</summary>
    SpanishToEnglish,
}