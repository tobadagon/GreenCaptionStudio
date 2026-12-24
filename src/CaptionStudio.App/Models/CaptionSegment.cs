namespace CaptionStudio.App.Models;

/// <summary>
/// One finished piece of caption text, delivered exactly once. The segmenter
/// produces these from the stream of raw <see cref="CaptionSnapshot"/>s: the
/// text is the collapsed pending text at the moment a boundary or the idle
/// rule completed it, and it is never delivered again even if the engine
/// revises those words later.
/// </summary>
/// <param name="WorkerId">The caption worker the text came from.</param>
/// <param name="Text">The finished text (whitespace runs collapsed to single spaces).</param>
/// <param name="CompletedAtUtc">When the segmenter completed this text (UTC).</param>
public sealed record CaptionSegment(string WorkerId, string Text, DateTime CompletedAtUtc);

/// <summary>
/// What one step of the caption segmenter produced: the segments that just
/// became finished (empty when nothing completed) and the unfinished text
/// that is still pending.
/// </summary>
/// <param name="Completed">The segments completed by this step, in order; never null.</param>
/// <param name="PendingText">The unfinished text still pending after this step (collapsed, possibly empty).</param>
public sealed record SegmenterUpdate(IReadOnlyList<CaptionSegment> Completed, string PendingText);