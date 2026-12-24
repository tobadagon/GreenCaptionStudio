namespace CaptionStudio.App.Models;

/// <summary>One row in the diagnostics "service connection status" list.</summary>
/// <param name="ServiceName">Display name of the service.</param>
/// <param name="State">Current lifecycle state.</param>
/// <param name="StatusText">Human-readable status shown in the UI.</param>
public sealed record ServiceStatusItem(string ServiceName, ServiceState State, string StatusText);