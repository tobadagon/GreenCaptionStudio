using CaptionStudio.App.Services.Translation;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Tests for whitespace and no-space-script word counting.</summary>
public class WordCounterTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("hello world", 2)]
    [InlineData("- hello", 2)]
    [InlineData("안녕하세요 여러분", 2)]
    [InlineData("你", 1)]
    [InlineData("你好", 1)]
    [InlineData("你好吗", 2)]
    [InlineData("今天天气很好。", 3)]
    [InlineData("こんにちは", 3)]
    [InlineData("コーヒー", 2)]
    [InlineData("我用Windows电脑", 3)]
    [InlineData("你好。你好", 2)]
    [InlineData("𠮷野家", 2)]
    public void Count_Examples(string text, int expected) =>
        Assert.Equal(expected, WordCounter.Count(text));

    [Theory]
    [InlineData("你。好", 2)]
    [InlineData("你好、「」!", 1)]
    [InlineData("。、「」!", 1)]
    [InlineData("ｺｰﾋｰ", 2)]
    [InlineData("\u3400\u3401", 1)]
    [InlineData("\uF900\uF901", 1)]
    [InlineData("\U00020000\U00020001", 1)]
    [InlineData("\U0002F800\U0002F801", 1)]
    [InlineData("\U00030000\U00030001", 1)]
    public void Count_ScriptBoundariesAndUnicodeRanges(string text, int expected) =>
        Assert.Equal(expected, WordCounter.Count(text));
}
