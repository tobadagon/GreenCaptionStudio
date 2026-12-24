using CaptionStudio.App.Configuration;

namespace CaptionStudio.App.Services.Abstractions;

/// <summary>Persistence for the application configuration file.</summary>
public interface IConfigStore
{
    /// <summary>Loads the configuration, or returns defaults when none exists yet.</summary>
    AppConfig Load();

    /// <summary>Saves the given configuration to persistent storage.</summary>
    Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default);
}