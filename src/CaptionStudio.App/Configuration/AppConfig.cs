using System.IO;
using CaptionStudio.App.Models;

namespace CaptionStudio.App.Configuration;

/// <summary>
/// Root application configuration, persisted as JSON under
/// %LOCALAPPDATA%\CaptionStudio.
///
/// The two translation workers always have separate entries with separate
/// configuration files, working directories and history databases.
/// </summary>
public sealed class AppConfig
{
    /// <summary>One entry per translation worker (English → Spanish, Spanish → English).</summary>
    public List<WorkerConfiguration> TranslationWorkers { get; set; } = new();

    /// <summary>General application settings.</summary>
    public GeneralSettings General { get; set; } = new();

    /// <summary>The conversation view restored when the application starts.</summary>
    public CaptionView CaptionView { get; set; } = CaptionView.Both;

    /// <summary>Language heard on this computer.</summary>
    public string FirstLanguage { get; set; } = "en-US";

    /// <summary>Language heard in the sandbox.</summary>
    public string SecondLanguage { get; set; } = "es-MX";

    /// <summary>
    /// Creates the default configuration. Paths are computed but nothing is
    /// written to disk until the configuration is explicitly saved.
    /// </summary>
    public static AppConfig CreateDefault(string dataDirectory) => new()
    {
        TranslationWorkers =
        [
            new WorkerConfiguration
            {
                Id = "en-es",
                DisplayName = "English → Spanish",
                Direction = TranslationDirection.EnglishToSpanish,
                LaunchProfile = LaunchProfile.Normal,
                WorkingDirectory = Path.Combine(dataDirectory, "workers", "en-es"),
                HistoryDatabasePath = Path.Combine(dataDirectory, "workers", "en-es", "history.db"),
                ConfigurationPath = Path.Combine(dataDirectory, "workers", "en-es", "worker.json"),
            },
            new WorkerConfiguration
            {
                Id = "es-en",
                DisplayName = "Spanish → English",
                Direction = TranslationDirection.SpanishToEnglish,
                LaunchProfile = LaunchProfile.Sandboxed,
                // No default sandbox: the user chooses the Sandboxie-Plus box for this
                // worker, because another program may already be using an existing one.
                SandboxName = null,
                WorkingDirectory = Path.Combine(dataDirectory, "workers", "es-en"),
                HistoryDatabasePath = Path.Combine(dataDirectory, "workers", "es-en", "history.db"),
                ConfigurationPath = Path.Combine(dataDirectory, "workers", "es-en", "worker.json"),
            },
        ],
    };
}

/// <summary>General, non-worker-specific settings.</summary>
public sealed class GeneralSettings
{
    /// <summary>How long session history is retained, in days.</summary>
    public int HistoryRetentionDays { get; set; } = 90;

    /// <summary>Whether the new-user welcome page has been finished.</summary>
    public bool WelcomeDone { get; set; } = false;
}