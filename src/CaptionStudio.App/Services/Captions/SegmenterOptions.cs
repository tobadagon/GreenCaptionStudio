namespace CaptionStudio.App.Services.Captions;

/// <summary>
/// Timing and size tuning for <see cref="CaptionSegmenter"/>. All values are
/// pure configuration; the segmenter never waits by itself, the caller feeds
/// it snapshots and <see cref="CaptionSegmenter.Tick"/> calls.
/// </summary>
public sealed record SegmenterOptions
{
    /// <summary>
    /// How long a boundary must keep its exact shape (same number of pending
    /// words before it, same comparison form of the word it follows) before
    /// the text up to it may be completed. Default 1.0 second.
    /// </summary>
    public TimeSpan StableTime { get; init; } = TimeSpan.FromSeconds(1.0);

    /// <summary>
    /// How long the pending text must stay unchanged (no new snapshot and no
    /// revision) before all of it is completed, even without a boundary.
    /// Default 1.5 seconds.
    /// </summary>
    public TimeSpan IdleTime { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// The minimum number of words that must follow a boundary before the text
    /// up to it may be completed, so a full stop that appears too early (and
    /// may vanish again) does not cut the stream short. Default 3.
    /// </summary>
    public int MinWordsAfter { get; init; } = 3;

    /// <summary>
    /// The maximum number of words that may remain pending. When more than
    /// this many words are pending, a part is cut off. Zero or less turns the
    /// limit off. Default 40.
    /// </summary>
    public int MaxPendingWords { get; init; } = 40;

    /// <summary>
    /// The newest words that a length cut never takes, because the engine
    /// still revises them. Negative counts as 0. Default 8.
    /// </summary>
    public int CutHoldBackWords { get; init; } = 8;

    /// <summary>
    /// The shortest part cut at a punctuation mark. Less than 1 counts as 1.
    /// Default 12.
    /// </summary>
    public int MinCutWords { get; init; } = 12;

    /// <summary>
    /// How many of the last completed words are kept to align new snapshots
    /// against, so the segmenter can tell which words are new even when old
    /// text was revised or scrolled off. Default 12.
    /// </summary>
    public int AlignmentWords { get; init; } = 12;
}