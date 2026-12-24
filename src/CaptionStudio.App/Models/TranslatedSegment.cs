namespace CaptionStudio.App.Models;

/// <summary>
/// The outcome of translating one finished caption segment, reported by the
/// translation pipeline. Every enqueued segment produces exactly one of
/// these, in the order the segments arrived: <see cref="Source"/> is the very
/// same <see cref="CaptionSegment"/> instance that was enqueued, so the page
/// can show each sentence with its own translation. A successful result has
/// <see cref="Translation"/> set and <see cref="Error"/> null; a failed one
/// has <see cref="Error"/> set (a short plain sentence that never contains
/// caption text or secrets) and <see cref="Translation"/> null.
/// </summary>
/// <param name="Source">The segment that was translated, the same instance that was enqueued.</param>
/// <param name="Translation">The translated text, or null when the request failed.</param>
/// <param name="Error">A short plain sentence describing the failure, or null on success.</param>
public sealed record TranslatedSegment(CaptionSegment Source, string? Translation, string? Error);