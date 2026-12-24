namespace CaptionStudio.App.Models;

/// <summary>
/// State of one environment check row on the Diagnostics page. The state is
/// always shown as text as well as colour, never by colour alone.
/// </summary>
public enum EnvironmentCheckState
{
    /// <summary>The check is running; nothing is known yet.</summary>
    Checking,

    /// <summary>The component was found on this PC.</summary>
    Found,

    /// <summary>The component is definitely not present on this PC.</summary>
    NotFound,

    /// <summary>
    /// The check could not tell: the item was unreadable or the discovery
    /// failed. Unknown is never used for a component that is simply absent.
    /// </summary>
    Unknown,
}

/// <summary>
/// One row of the "This computer" card on the Diagnostics page: what
/// environment discovery really found on this PC.
/// </summary>
/// <param name="Name">Display name of the checked component.</param>
/// <param name="State">Current state of the check.</param>
/// <param name="Detail">
/// A short plain sentence: the version when found, the sandbox names when a
/// list was read, or what is missing and which feature needs it.
/// </param>
/// <param name="Path">The full path of the executable, or null when none applies.</param>
public sealed record EnvironmentCheckItem(string Name, EnvironmentCheckState State, string Detail, string? Path);