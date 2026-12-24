using CaptionStudio.App.Configuration;
using CaptionStudio.App.Models;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="AppConfig.CreateDefault"/>. The data directory is a
/// made-up path and nothing is written to disk; none of these tests touch
/// the real system.
/// </summary>
public class AppConfigTests
{
    private const string FakeDataDirectory = @"X:\captionstudio-data";

    [Fact]
    public void CreateDefault_HasOneWorkerPerDirection()
    {
        var config = AppConfig.CreateDefault(FakeDataDirectory);

        Assert.Equal(2, config.TranslationWorkers.Count);
        Assert.Contains(config.TranslationWorkers, worker => worker.Id == "en-es");
        Assert.Contains(config.TranslationWorkers, worker => worker.Id == "es-en");
    }

    [Fact]
    public void CreateDefault_SpanishToEnglishWorker_IsSandboxed_WithNoSandboxChosen()
    {
        var config = AppConfig.CreateDefault(FakeDataDirectory);
        var worker = config.TranslationWorkers.Single(w => w.Id == "es-en");

        Assert.Equal(LaunchProfile.Sandboxed, worker.LaunchProfile);
        Assert.Null(worker.SandboxName);
    }

    [Fact]
    public void CreateDefault_NoWorkerUsesTheCaptionsSandbox()
    {
        var config = AppConfig.CreateDefault(FakeDataDirectory);

        Assert.DoesNotContain(config.TranslationWorkers, worker => worker.SandboxName == "Captions");
    }

    [Fact]
    public void CreateDefault_EachWorkerHasItsOwnPaths()
    {
        var config = AppConfig.CreateDefault(FakeDataDirectory);
        var englishToSpanish = config.TranslationWorkers.Single(w => w.Id == "en-es");
        var spanishToEnglish = config.TranslationWorkers.Single(w => w.Id == "es-en");

        Assert.NotEqual(englishToSpanish.WorkingDirectory, spanishToEnglish.WorkingDirectory);
        Assert.NotEqual(englishToSpanish.HistoryDatabasePath, spanishToEnglish.HistoryDatabasePath);
        Assert.NotEqual(englishToSpanish.ConfigurationPath, spanishToEnglish.ConfigurationPath);
    }
}