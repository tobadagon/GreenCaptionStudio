using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Translation;

namespace CaptionStudio.App.Configuration;

/// <summary>
/// Loads and saves <see cref="AppConfig"/> as JSON. By default the file lives
/// under %LOCALAPPDATA%\CaptionStudio; a test or an alternate install can
/// point the store at another directory. When no configuration file exists,
/// the default configuration is returned without touching the disk.
///
/// Saves write a temporary file first and then replace the old file in one
/// step, so a crash mid-write can never leave a half-written configuration
/// behind. A damaged file is preserved as <c>caption-studio.damaged.json</c>
/// before the defaults are returned, so settings are never silently lost.
/// </summary>
public sealed class AppConfigStore : IConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Default root directory for all Caption Studio application data.</summary>
    public static string DefaultDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptionStudio");

    /// <summary>Root directory this store reads from and writes to.</summary>
    public string DataDirectory { get; }

    /// <summary>Full path of the main configuration file.</summary>
    public string ConfigurationFilePath { get; }

    /// <summary>Creates a store over the default data directory.</summary>
    public AppConfigStore() : this(DefaultDataDirectory)
    {
    }

    /// <summary>Creates a store over <paramref name="dataDirectory"/>.</summary>
    public AppConfigStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = dataDirectory;
        ConfigurationFilePath = Path.Combine(dataDirectory, "caption-studio.json");
    }

    public AppConfig Load()
    {
        if (!File.Exists(ConfigurationFilePath))
        {
            return AppConfig.CreateDefault(DataDirectory);
        }

        AppConfig? config = null;
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigurationFilePath), JsonOptions);
        }
        catch (JsonException)
        {
            // A corrupted configuration must not prevent the application from starting.
        }

        if (config is null || IsDamaged(config))
        {
            // The file exists but cannot be used as a configuration: either
            // it is not valid JSON, or it contains explicit nulls in
            // positions the model declares non-nullable. Preserve it before
            // falling back, so the user's settings are not silently lost.
            PreserveDamagedFile();
            return AppConfig.CreateDefault(DataDirectory);
        }

        foreach (var worker in config.TranslationWorkers)
        {
            if (worker.Translation.PromptTemplate == ChatProviderOptions.PreviousDefaultPromptTemplate)
            {
                worker.Translation.PromptTemplate = ChatProviderOptions.DefaultPromptTemplate;
            }
        }

        return config;
    }

    /// <summary>
    /// Returns whether a deserialized configuration carries explicit nulls
    /// that the JSON syntax alone would accept but that would crash the
    /// application later: a null <see cref="AppConfig.TranslationWorkers"/>
    /// list, a null entry inside that list, a null
    /// <see cref="AppConfig.General"/>, or a worker whose
    /// <see cref="WorkerConfiguration.Translation"/> is null. Such a file is
    /// treated as damaged, exactly like a file that cannot be parsed.
    /// </summary>
    private static bool IsDamaged(AppConfig config) =>
        config.TranslationWorkers is null
        || config.General is null
        || config.TranslationWorkers.Any(worker => worker is null || worker.Translation is null);

    public async Task SaveAsync(AppConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(config, JsonOptions);

        // Write to a temporary file in the same folder, then replace the old
        // file in one step, so a crash mid-write cannot leave a half-written
        // configuration behind.
        var temporaryPath = ConfigurationFilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, ConfigurationFilePath, overwrite: true);
        }
        catch
        {
            TryDeleteTemporary(temporaryPath);
            throw;
        }
    }

    private void PreserveDamagedFile()
    {
        var damagedPath = Path.Combine(DataDirectory, "caption-studio.damaged.json");
        try
        {
            File.Copy(ConfigurationFilePath, damagedPath, overwrite: true);
        }
        catch (IOException)
        {
            // Best effort: failing to preserve the damaged file must not
            // stop the application from starting with its defaults.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteTemporary(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the save already failed; never mask that failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}