using CaptionStudio.App.Models;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Trivial smoke tests that verify the test project builds, references the app
/// project and that <see cref="RealSystemFactAttribute.GetSkipReason"/> behaves
/// as documented. None of these tests touch the real system.
/// </summary>
public class SmokeTests
{
    [Fact]
    public void CaptionMessage_KeepsItsText()
    {
        var message = new CaptionMessage(
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            "hello world",
            IsTranslation: false);

        Assert.Equal("hello world", message.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    public void GetSkipReason_NonOneValue_ReturnsReason(string? value)
    {
        Assert.NotNull(RealSystemFactAttribute.GetSkipReason(value));
    }

    [Fact]
    public void GetSkipReason_One_ReturnsNull()
    {
        Assert.Null(RealSystemFactAttribute.GetSkipReason("1"));
    }
}