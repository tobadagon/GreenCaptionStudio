using CaptionStudio.App.Models;
using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="TranslationSettings"/>: the documented defaults, the
/// <see cref="TranslationSettings.IsConfigured"/> rule and every validation
/// rule of <see cref="TranslationSettings.Validate"/>. Nothing touches disk
/// or the real system.
/// </summary>
public class TranslationSettingsTests
{
    private static TranslationSettings Valid() => new()
    {
        BaseUrl = "http://localhost:11434/v1",
        Model = "qwen2.5:14b",
    };

    [Fact]
    public void Defaults_MatchTheDocumentedValues()
    {
        var settings = new TranslationSettings();

        Assert.Equal(TranslationServiceKind.AiModel, settings.Service);   // the default service
        Assert.Equal(string.Empty, settings.BaseUrl);
        Assert.Equal(string.Empty, settings.Model);
        Assert.Equal(ChatProviderOptions.DefaultPromptTemplate, settings.PromptTemplate);
        Assert.Equal(0.2, settings.Temperature);
        Assert.Equal(4, settings.ContextSize);
        Assert.Equal(15, settings.TimeoutSeconds);
    }

    [Fact]
    public void IsConfigured_RequiresBothAddressAndModel()
    {
        Assert.False(new TranslationSettings().IsConfigured);

        var noAddress = Valid();
        noAddress.BaseUrl = "   ";
        Assert.False(noAddress.IsConfigured);

        var noModel = Valid();
        noModel.Model = string.Empty;
        Assert.False(noModel.IsConfigured);

        Assert.True(Valid().IsConfigured);
    }

    [Fact]
    public void IsConfigured_Google_IsTrueWithoutAddressOrModel()
    {
        // Google has no address or model; the service choice alone counts.
        var google = new TranslationSettings { Service = TranslationServiceKind.Google };

        Assert.True(google.IsConfigured);
    }

    [Fact]
    public void IsConfigured_GoogleFree_IsTrueWithoutAddressOrModel()
    {
        // The free Google service needs neither an address, a model nor a key;
        // the service choice alone counts.
        var googleFree = new TranslationSettings { Service = TranslationServiceKind.GoogleFree };

        Assert.True(googleFree.IsConfigured);
    }

    [Fact]
    public void Validate_CompletelyValidSettings_ReturnNoProblems()
    {
        Assert.Empty(Valid().Validate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankAddress_IsReported(string baseUrl)
    {
        var settings = Valid();
        settings.BaseUrl = baseUrl;

        Assert.Contains("Enter the service address.", settings.Validate());
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("localhost:11434")]
    [InlineData("/v1/chat/completions")]
    [InlineData("ftp://example.com/v1")]
    [InlineData("file:///c:/tmp")]
    [InlineData("http://user:secret@example.com/v1")]
    [InlineData("https://user@example.com/v1")]
    public void Validate_AddressOutsideTheRules_IsReported(string baseUrl)
    {
        var settings = Valid();
        settings.BaseUrl = baseUrl;

        Assert.Contains(
            "The service address must start with http:// or https:// and must not contain a user name or password.",
            settings.Validate());
    }

    [Fact]
    public void Validate_AddressWithUserInfo_IsReportedWithoutEchoingIt()
    {
        var settings = Valid();
        settings.BaseUrl = "http://user:topsecret@example.com/v1";

        var problems = settings.Validate();

        Assert.Single(problems);
        Assert.DoesNotContain("topsecret", string.Join(" | ", problems));
    }

    [Theory]
    [InlineData("http://localhost:11434/v1")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("https://api.example.com/v1")]
    [InlineData("https://api.example.com/v1/")]
    public void Validate_AbsoluteHttpOrHttpsUrl_IsAccepted(string baseUrl)
    {
        var settings = Valid();
        settings.BaseUrl = baseUrl;

        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Validate_UppercaseScheme_IsAccepted()
    {
        var settings = Valid();
        settings.BaseUrl = "HTTPS://API.EXAMPLE.COM/v1";

        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_MissingModel_IsReported(string model)
    {
        var settings = Valid();
        settings.Model = model;

        Assert.Contains("Enter the name of the model.", settings.Validate());
    }

    [Fact]
    public void Validate_PromptWithoutSourcePlaceholder_IsReported()
    {
        var settings = Valid();
        settings.PromptTemplate = "Translate the speech from {target}.";

        Assert.Contains("The instructions must contain {source}.", settings.Validate());
    }

    [Fact]
    public void Validate_PromptWithoutTargetPlaceholder_IsReported()
    {
        var settings = Valid();
        settings.PromptTemplate = "Translate the speech from {source}.";

        Assert.Contains("The instructions must contain {target}.", settings.Validate());
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(2.1)]
    [InlineData(double.NaN)]
    public void Validate_TemperatureOutsideZeroToTwo_IsReported(double temperature)
    {
        var settings = Valid();
        settings.Temperature = temperature;

        Assert.Contains("The temperature must be between 0 and 2.", settings.Validate());
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.2)]
    [InlineData(2.0)]
    public void Validate_TemperatureAtTheBounds_IsAccepted(double temperature)
    {
        var settings = Valid();
        settings.Temperature = temperature;

        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(21)]
    public void Validate_ContextSizeOutsideZeroToTwenty_IsReported(int contextSize)
    {
        var settings = Valid();
        settings.ContextSize = contextSize;

        Assert.Contains("The context size must be between 0 and 20.", settings.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(20)]
    public void Validate_ContextSizeAtTheBounds_IsAccepted(int contextSize)
    {
        var settings = Valid();
        settings.ContextSize = contextSize;

        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void Validate_TimeoutOutsideOneTo120_IsReported(int timeoutSeconds)
    {
        var settings = Valid();
        settings.TimeoutSeconds = timeoutSeconds;

        Assert.Contains("The timeout must be between 1 and 120 seconds.", settings.Validate());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(120)]
    public void Validate_TimeoutAtTheBounds_IsAccepted(int timeoutSeconds)
    {
        var settings = Valid();
        settings.TimeoutSeconds = timeoutSeconds;

        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Validate_MultipleProblems_ReturnsOneSentencePerRule()
    {
        var settings = new TranslationSettings();
        settings.Temperature = 5;
        settings.ContextSize = 50;
        settings.TimeoutSeconds = 0;

        var problems = settings.Validate();

        // Blank address, blank model, temperature, context size and timeout.
        Assert.Equal(5, problems.Count);
        Assert.All(problems, problem => Assert.False(string.IsNullOrWhiteSpace(problem)));
    }

    [Fact]
    public void Validate_Google_ChecksOnlyTheTimeout()
    {
        // With Google selected the address, model and instructions are not
        // used, so their rules do not apply — even when they are blank or
        // nonsense. Only the timeout still matters.
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.Google,
            BaseUrl = string.Empty,
            Model = string.Empty,
            PromptTemplate = "no placeholders here",
            Temperature = 5,
            ContextSize = 50,
        };

        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void Validate_Google_TimeoutOutsideOneTo120_IsReported(int timeoutSeconds)
    {
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.Google,
            TimeoutSeconds = timeoutSeconds,
        };

        Assert.Equal(["The timeout must be between 1 and 120 seconds."], settings.Validate());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(120)]
    public void Validate_Google_TimeoutAtTheBounds_IsAccepted(int timeoutSeconds)
    {
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.Google,
            TimeoutSeconds = timeoutSeconds,
        };

        Assert.Empty(settings.Validate());
    }

    [Fact]
    public void Validate_GoogleFree_ChecksOnlyTheTimeout()
    {
        // The free Google service is like the keyed one: the address, model
        // and instructions are not used, so their rules do not apply. Only
        // the timeout still matters.
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.GoogleFree,
            BaseUrl = string.Empty,
            Model = string.Empty,
            PromptTemplate = "no placeholders here",
            Temperature = 5,
            ContextSize = 50,
        };

        Assert.Empty(settings.Validate());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void Validate_GoogleFree_TimeoutOutsideOneTo120_IsReported(int timeoutSeconds)
    {
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.GoogleFree,
            TimeoutSeconds = timeoutSeconds,
        };

        Assert.Equal(["The timeout must be between 1 and 120 seconds."], settings.Validate());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(120)]
    public void Validate_GoogleFree_TimeoutAtTheBounds_IsAccepted(int timeoutSeconds)
    {
        var settings = new TranslationSettings
        {
            Service = TranslationServiceKind.GoogleFree,
            TimeoutSeconds = timeoutSeconds,
        };

        Assert.Empty(settings.Validate());
    }
}