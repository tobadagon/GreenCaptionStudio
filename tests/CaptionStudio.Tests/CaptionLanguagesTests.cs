using CaptionStudio.App.Models;
using Xunit;

namespace CaptionStudio.Tests;

public class CaptionLanguagesTests
{
    [Fact]
    public void All_Has21EntriesInOrderWithUniqueCodesAndNames()
    {
        string[] codes =
        [
            "zh-CN", "zh-HK", "zh-TW", "da-DK", "en-AU", "en-CA", "en-IN",
            "en-IE", "en-NZ", "en-GB", "en-US", "fr-CA", "fr-FR", "de-DE",
            "it-IT", "ja-JP", "ko-KR", "pt-BR", "pt-PT", "es-MX", "es-ES",
        ];

        Assert.Equal(21, CaptionLanguages.All.Count);
        Assert.Equal(codes, CaptionLanguages.All.Select(language => language.Code));
        Assert.Equal(21, CaptionLanguages.All.Select(language => language.Code).Distinct().Count());
        Assert.Equal(21, CaptionLanguages.All.Select(language => language.Name).Distinct().Count());
    }

    [Fact]
    public void TranslationName_CoversAllLanguages()
    {
        string[] expected =
        [
            "Chinese (Simplified)", "Chinese (Traditional)", "Chinese (Traditional)",
            "Danish", "English", "English", "English", "English", "English", "English",
            "English", "French", "French", "German", "Italian", "Japanese", "Korean",
            "Portuguese", "Portuguese", "Spanish", "Spanish",
        ];

        Assert.Equal(expected, CaptionLanguages.All.Select(language => language.TranslationName));
    }

    [Fact]
    public void GoogleCode_CoversEveryDistinctTranslationName()
    {
        foreach (string name in CaptionLanguages.All.Select(language => language.TranslationName).Distinct())
        {
            Assert.NotNull(CaptionLanguages.GoogleCode(name));
        }
    }

    [Fact]
    public void Find_IgnoresCase()
    {
        foreach (CaptionLanguage language in CaptionLanguages.All)
        {
            Assert.Same(language, CaptionLanguages.Find(language.Code.ToUpperInvariant()));
            Assert.Same(language, CaptionLanguages.Find(language.Code.ToLowerInvariant()));
        }
    }

    [Fact]
    public void Find_ReturnsNullForUnknownOrNull()
    {
        Assert.Null(CaptionLanguages.Find("xx-XX"));
        Assert.Null(CaptionLanguages.Find(null));
    }

    [Fact]
    public void Language_IsPartBeforeFirstDash()
    {
        var language = new CaptionLanguage("es-MX", "Spanish (Mexico)", "Spanish");

        Assert.Equal("es", language.Language);
    }
}
