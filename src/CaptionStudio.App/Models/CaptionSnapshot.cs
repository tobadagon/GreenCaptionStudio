namespace CaptionStudio.App.Models;

/// <summary>
/// The caption engine's full visible caption text at one moment, read from a
/// caption source. The text is raw and possibly unfinished; later snapshots
/// may revise earlier text. Live Captions exposes no final-sentence flag, so
/// there is no "IsFinal" here either. This differs from
/// <see cref="CaptionMessage"/>, which is one line ready for the UI.
/// </summary>
/// <param name="WorkerId">The caption worker that produced this snapshot.</param>
/// <param name="Text">The full visible caption text at that moment (raw, possibly unfinished).</param>
/// <param name="ObservedAtUtc">When the snapshot was observed (UTC).</param>
public sealed record CaptionSnapshot(string WorkerId, string Text, DateTime ObservedAtUtc);