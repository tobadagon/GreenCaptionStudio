using CaptionStudio.App.Models;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Finds the components this app needs on this machine.</summary>
public interface IEnvironmentDiscovery
{
    /// <summary>
    /// Discovers Live Captions, Sandboxie-Plus and its sandbox boxes. Never
    /// throws for missing or unreadable items: they are reported in the
    /// returned report.
    /// </summary>
    EnvironmentReport Discover();
}