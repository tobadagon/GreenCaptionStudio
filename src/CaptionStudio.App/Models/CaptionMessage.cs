namespace CaptionStudio.App.Models;

/// <summary>
/// One line of recognized caption text or its translation, as delivered by a
/// worker.
/// </summary>
/// <param name="TimestampUtc">When the caption was produced (UTC).</param>
/// <param name="Text">The caption or translated text.</param>
/// <param name="IsTranslation">Whether this message is a translation (false = original caption).</param>
public sealed record CaptionMessage(DateTime TimestampUtc, string Text, bool IsTranslation);