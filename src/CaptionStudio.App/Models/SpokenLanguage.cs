namespace CaptionStudio.App.Models;

/// <summary>
/// The language a caller speaks. Windows Live Captions recognizes both; the
/// conversation view shows which side produced each finished sentence.
/// </summary>
public enum SpokenLanguage
{
    /// <summary>The caller speaks English.</summary>
    English,

    /// <summary>The caller speaks Spanish.</summary>
    Spanish,
}