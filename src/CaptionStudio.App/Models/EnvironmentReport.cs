namespace CaptionStudio.App.Models;

/// <summary>
/// What environment discovery found on this machine: Live Captions,
/// Sandboxie-Plus and the sandbox boxes.
/// </summary>
/// <param name="LiveCaptions">Whether Live Captions was found and where.</param>
/// <param name="SandboxiePlus">Whether Sandboxie-Plus was found and where.</param>
/// <param name="Sandboxes">The sandbox boxes read from Sandboxie.ini.</param>
public sealed record EnvironmentReport(
    ComponentInfo LiveCaptions,
    ComponentInfo SandboxiePlus,
    SandboxList Sandboxes)
{
    /// <summary>The speech languages installed for Live Captions.</summary>
    public IReadOnlyList<string> SpeechLanguages { get; init; } = [];
}

/// <summary>
/// One installed component: where it was found (if it was), its version and a
/// short plain sentence for the user.
/// </summary>
/// <param name="IsFound">True when the component was found.</param>
/// <param name="Path">The full path of the executable, or null when not found.</param>
/// <param name="Version">The version string, or null when unavailable.</param>
/// <param name="Detail">
/// A short plain sentence: what was found, or what is missing and which
/// feature needs it.
/// </param>
public sealed record ComponentInfo(bool IsFound, string? Path, string? Version, string Detail);

/// <summary>
/// The sandbox boxes read from Sandboxie.ini.
/// </summary>
/// <param name="IsReadable">True when a Sandboxie.ini could be read.</param>
/// <param name="Names">The box names in file order; empty when unreadable.</param>
/// <param name="Detail">
/// A short plain sentence: what was found, or what is missing and which
/// feature needs it.
/// </param>
public sealed record SandboxList(bool IsReadable, IReadOnlyList<string> Names, string Detail);