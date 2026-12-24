namespace CaptionStudio.App.Services.Abstractions;

/// <summary>
/// Reads and, only where the surrounding environment permits it, writes the
/// recognition language used by Live Captions.
/// </summary>
public interface ICaptionLanguageStore
{
    /// <summary>Reads the current language, or returns null when it is unavailable.</summary>
    string? Read();

    /// <summary>Writes the requested language.</summary>
    /// <param name="language">The language tag to store.</param>
    void Write(string language);
}
