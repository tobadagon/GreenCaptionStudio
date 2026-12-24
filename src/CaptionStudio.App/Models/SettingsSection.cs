namespace CaptionStudio.App.Models;

/// <summary>One placeholder section on the Settings view.</summary>
/// <param name="Title">Section heading.</param>
/// <param name="Description">What the section will control once implemented.</param>
public sealed record SettingsSection(string Title, string Description);