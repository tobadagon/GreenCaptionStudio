using System.IO;
using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="AppConfigStore"/>: the custom data directory, the
/// save/load round trip (including the per-worker translation settings and
/// the user-chosen sandbox name), atomic saves, preservation of damaged
/// files and loading older files without a Translation section. Every test
/// uses a fresh folder under the system temp path with a GUID name and
/// deletes only that folder afterwards.
/// </summary>
public sealed class AppConfigStoreTests : IDisposable
{
    private readonly string _directory;

    public AppConfigStoreTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "CaptionStudio.Tests.AppConfigStore." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string ConfigPath => Path.Combine(_directory, "caption-studio.json");

    [Fact]
    public void Constructor_WithABlankDirectory_Throws()
    {
        Assert.Throws<ArgumentException>(() => new AppConfigStore("   "));
    }

    [Fact]
    public void ParameterlessConstructor_UsesTheDefaultDataDirectory()
    {
        var store = new AppConfigStore();

        Assert.Equal(AppConfigStore.DefaultDataDirectory, store.DataDirectory);
        Assert.Equal(
            Path.Combine(AppConfigStore.DefaultDataDirectory, "caption-studio.json"),
            store.ConfigurationFilePath);
    }

    [Fact]
    public void Load_WhenNoFileExists_ReturnsDefaultsWithoutWriting()
    {
        var store = new AppConfigStore(_directory);

        var config = store.Load();

        Assert.Equal(2, config.TranslationWorkers.Count);
        Assert.Equal("en-US", config.FirstLanguage);
        Assert.Equal("es-MX", config.SecondLanguage);
        Assert.False(File.Exists(ConfigPath));
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    [Fact]
    public async Task SaveAsync_CreatesTheDirectoryAndTheFile()
    {
        var nested = Path.Combine(_directory, "nested", "data");
        var store = new AppConfigStore(nested);

        await store.SaveAsync(AppConfig.CreateDefault(nested));

        Assert.True(File.Exists(Path.Combine(nested, "caption-studio.json")));
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsTheConfiguration()
    {
        var store = new AppConfigStore(_directory);
        var config = AppConfig.CreateDefault(_directory);
        config.FirstLanguage = "en-GB";
        config.SecondLanguage = "fr-FR";

        config.TranslationWorkers.Single(w => w.Id == "es-en").SandboxName = "MySandbox";

        var translation = config.TranslationWorkers.Single(w => w.Id == "en-es").Translation;
        translation.BaseUrl = "http://localhost:11434/v1";
        translation.Model = "qwen2.5:14b";
        translation.PromptTemplate = "Translate from {source} to {target}.";
        translation.Temperature = 0.4;
        translation.ContextSize = 8;
        translation.TimeoutSeconds = 30;
        translation.Service = TranslationServiceKind.Google;

        await store.SaveAsync(config);

        var reloaded = new AppConfigStore(_directory).Load();

        Assert.Equal("en-GB", reloaded.FirstLanguage);
        Assert.Equal("fr-FR", reloaded.SecondLanguage);
        var spanishToEnglish = reloaded.TranslationWorkers.Single(w => w.Id == "es-en");
        Assert.Equal("MySandbox", spanishToEnglish.SandboxName);

        var englishToSpanish = reloaded.TranslationWorkers.Single(w => w.Id == "en-es");
        Assert.Equal("http://localhost:11434/v1", englishToSpanish.Translation.BaseUrl);
        Assert.Equal("qwen2.5:14b", englishToSpanish.Translation.Model);
        Assert.Equal("Translate from {source} to {target}.", englishToSpanish.Translation.PromptTemplate);
        Assert.Equal(0.4, englishToSpanish.Translation.Temperature);
        Assert.Equal(8, englishToSpanish.Translation.ContextSize);
        Assert.Equal(30, englishToSpanish.Translation.TimeoutSeconds);
        Assert.Equal(TranslationServiceKind.Google, englishToSpanish.Translation.Service);
        Assert.True(englishToSpanish.Translation.IsConfigured);
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsCaptionView()
    {
        var store = new AppConfigStore(_directory);
        var config = AppConfig.CreateDefault(_directory);
        config.CaptionView = CaptionView.OriginalOnly;

        await store.SaveAsync(config);

        var reloaded = new AppConfigStore(_directory).Load();
        Assert.Equal(CaptionView.OriginalOnly, reloaded.CaptionView);
    }

    [Fact]
    public void Load_FileWithoutCaptionView_UsesBoth()
    {
        const string older = """
            {
              "TranslationWorkers": []
            }
            """;
        File.WriteAllText(ConfigPath, older);

        var config = new AppConfigStore(_directory).Load();

        Assert.Equal(CaptionView.Both, config.CaptionView);
    }

    [Fact]
    public async Task Load_ReplacesPreviousDefaultPromptAndKeepsCustomPrompt()
    {
        var store = new AppConfigStore(_directory);
        var config = AppConfig.CreateDefault(_directory);
        config.TranslationWorkers[0].Translation.PromptTemplate = ChatProviderOptions.PreviousDefaultPromptTemplate;
        config.TranslationWorkers[1].Translation.PromptTemplate = "Custom prompt";
        await store.SaveAsync(config);
        var saved = File.ReadAllText(ConfigPath);

        var loaded = store.Load();

        Assert.Equal(ChatProviderOptions.DefaultPromptTemplate, loaded.TranslationWorkers[0].Translation.PromptTemplate);
        Assert.Equal("Custom prompt", loaded.TranslationWorkers[1].Translation.PromptTemplate);
        Assert.Equal(saved, File.ReadAllText(ConfigPath));
    }

    [Fact]
    public async Task SaveThenLoad_GoogleService_RoundTripsAndKeepsOtherSettings()
    {
        var store = new AppConfigStore(_directory);
        var config = AppConfig.CreateDefault(_directory);
        var translation = config.TranslationWorkers[0].Translation;
        translation.Service = TranslationServiceKind.Google;
        translation.BaseUrl = "http://localhost:11434/v1";   // kept, but unused by Google
        translation.Model = "kept-model";

        await store.SaveAsync(config);

        var reloaded = new AppConfigStore(_directory).Load();
        var reloadedTranslation = reloaded.TranslationWorkers[0].Translation;

        Assert.Equal(TranslationServiceKind.Google, reloadedTranslation.Service);
        Assert.Equal("http://localhost:11434/v1", reloadedTranslation.BaseUrl);
        Assert.Equal("kept-model", reloadedTranslation.Model);
        Assert.Equal(TranslationServiceKind.AiModel, reloaded.TranslationWorkers[1].Translation.Service);
    }

    [Fact]
    public async Task SaveAsync_ReplacesAnExistingFileCompletely()
    {
        var store = new AppConfigStore(_directory);
        await store.SaveAsync(AppConfig.CreateDefault(_directory));

        var changed = AppConfig.CreateDefault(_directory);
        changed.TranslationWorkers[0].SandboxName = "Chosen";
        await store.SaveAsync(changed);

        var reloaded = store.Load();
        Assert.Equal("Chosen", reloaded.TranslationWorkers[0].SandboxName);

        // Only the configuration file remains: no temporary file is left over.
        var files = Directory.GetFiles(_directory);
        Assert.Single(files);
        Assert.Equal(ConfigPath, files[0]);
    }

    [Fact]
    public async Task SaveAsync_StoresNoApiKeyBecauseTheModelHasNone()
    {
        // The configuration model carries no key at all; this test pins that
        // down so a key can never sneak into the file unnoticed.
        var store = new AppConfigStore(_directory);
        var config = AppConfig.CreateDefault(_directory);
        config.TranslationWorkers[0].Translation.BaseUrl = "http://localhost:11434/v1";
        config.TranslationWorkers[0].Translation.Model = "qwen2.5:14b";

        await store.SaveAsync(config);

        var json = File.ReadAllText(ConfigPath);
        Assert.DoesNotContain("ApiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("api_key", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_WhenTheFileIsDamaged_PreservesItAndReturnsDefaults()
    {
        const string damaged = "{ this is not json";
        File.WriteAllText(ConfigPath, damaged);

        var config = new AppConfigStore(_directory).Load();

        Assert.Equal(2, config.TranslationWorkers.Count);

        var preserved = Path.Combine(_directory, "caption-studio.damaged.json");
        Assert.True(File.Exists(preserved));
        Assert.Equal(damaged, File.ReadAllText(preserved));

        // The original file is left untouched for inspection.
        Assert.Equal(damaged, File.ReadAllText(ConfigPath));
    }

    [Theory]
    [InlineData(
        """
        {
          "TranslationWorkers": null,
          "General": { "HistoryRetentionDays": 30 }
        }
        """)]
    [InlineData(
        """
        {
          "TranslationWorkers": [
            { "Id": "en-es", "DisplayName": "English to Spanish" }
          ],
          "General": null
        }
        """)]
    [InlineData(
        """
        {
          "TranslationWorkers": [ null ],
          "General": { "HistoryRetentionDays": 30 }
        }
        """)]
    [InlineData(
        """
        {
          "TranslationWorkers": [
            { "Id": "en-es", "DisplayName": "English to Spanish", "Translation": null }
          ],
          "General": { "HistoryRetentionDays": 30 }
        }
        """)]
    public void Load_ExplicitNullsInJson_AreTreatedAsDamaged(string json)
    {
        File.WriteAllText(ConfigPath, json);

        var config = new AppConfigStore(_directory).Load();

        // The defaults are returned, exactly as for any other damaged file.
        Assert.Equal(2, config.TranslationWorkers.Count);
        Assert.Equal(90, config.General.HistoryRetentionDays);
        Assert.All(config.TranslationWorkers, worker => Assert.NotNull(worker.Translation));

        // The damaged file is preserved unchanged next to the original.
        var preserved = Path.Combine(_directory, "caption-studio.damaged.json");
        Assert.True(File.Exists(preserved));
        Assert.Equal(json, File.ReadAllText(preserved));
    }

    [Fact]
    public void Load_OlderFileWithoutTranslation_UsesTheDefaultSettings()
    {
        const string older = """
            {
              "TranslationWorkers": [
                {
                  "Id": "en-es",
                  "DisplayName": "English to Spanish",
                  "Direction": "EnglishToSpanish",
                  "LaunchProfile": "Normal"
                }
              ]
            }
            """;
        File.WriteAllText(ConfigPath, older);

        var config = new AppConfigStore(_directory).Load();

        var worker = Assert.Single(config.TranslationWorkers);
        Assert.Equal("en-US", config.FirstLanguage);
        Assert.Equal("es-MX", config.SecondLanguage);
        Assert.Equal("en-es", worker.Id);
        Assert.NotNull(worker.Translation);
        Assert.Equal(string.Empty, worker.Translation.BaseUrl);
        Assert.Equal(string.Empty, worker.Translation.Model);
        Assert.Equal(ChatProviderOptions.DefaultPromptTemplate, worker.Translation.PromptTemplate);
        Assert.Equal(0.2, worker.Translation.Temperature);
        Assert.Equal(4, worker.Translation.ContextSize);
        Assert.Equal(15, worker.Translation.TimeoutSeconds);
        Assert.False(worker.Translation.IsConfigured);
    }

    [Fact]
    public void Load_OlderFileWithoutService_LoadsAiModel()
    {
        // A file written before the Service choice existed has no "Service"
        // key; the settings must load as an AI model, the documented default.
        const string older = """
            {
              "TranslationWorkers": [
                {
                  "Id": "en-es",
                  "DisplayName": "English to Spanish",
                  "Direction": "EnglishToSpanish",
                  "Translation":
                  {
                    "BaseUrl": "http://localhost:11434/v1",
                    "Model": "qwen2.5:14b",
                    "TimeoutSeconds": 20
                  }
                }
              ]
            }
            """;
        File.WriteAllText(ConfigPath, older);

        var config = new AppConfigStore(_directory).Load();

        var worker = Assert.Single(config.TranslationWorkers);
        Assert.Equal(TranslationServiceKind.AiModel, worker.Translation.Service);
        Assert.Equal("http://localhost:11434/v1", worker.Translation.BaseUrl);
        Assert.Equal("qwen2.5:14b", worker.Translation.Model);
        Assert.Equal(20, worker.Translation.TimeoutSeconds);
        Assert.True(worker.Translation.IsConfigured);
    }

    [Fact]
    public void Load_UnknownService_IsTreatedAsDamaged()
    {
        // A Service value the app does not know cannot be loaded safely; the
        // file is preserved and the defaults are returned, like any other
        // unreadable file.
        const string unknown = """
            {
              "TranslationWorkers": [
                {
                  "Id": "en-es",
                  "DisplayName": "English to Spanish",
                  "Direction": "EnglishToSpanish",
                  "Translation": { "Service": "DeepL" }
                }
              ]
            }
            """;
        File.WriteAllText(ConfigPath, unknown);

        var config = new AppConfigStore(_directory).Load();

        // The defaults are returned, exactly as for any other damaged file.
        Assert.Equal(2, config.TranslationWorkers.Count);
        Assert.All(config.TranslationWorkers, worker => Assert.Equal(TranslationServiceKind.AiModel, worker.Translation.Service));

        // The damaged file is preserved unchanged next to the original.
        var preserved = Path.Combine(_directory, "caption-studio.damaged.json");
        Assert.True(File.Exists(preserved));
        Assert.Equal(unknown, File.ReadAllText(preserved));
    }
}