using CaptionStudio.App.Services.Workers;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>Tests for the hide and show worker protocol messages.</summary>
public sealed class WorkerMessageTests
{
    [Theory]
    [InlineData("hide")]
    [InlineData("show")]
    public void Parse_HideAndShow_RoundTrips(string kind)
    {
        var message = new WorkerMessage(kind);

        WorkerMessage? parsed = WorkerMessage.Parse(message.ToJson());

        Assert.Equal(message, parsed);
        Assert.Equal(message, WorkerMessage.Parse(message.ToJsonLine().TrimEnd('\n')));
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("show")]
    public void Parse_HideAndShow_RejectUnusedFields(string kind)
    {
        DateTime time = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        Assert.Null(WorkerMessage.Parse(new WorkerMessage(kind, Token: "token").ToJson()));
        Assert.Null(WorkerMessage.Parse(new WorkerMessage(kind, Text: "text").ToJson()));
        Assert.Null(WorkerMessage.Parse(new WorkerMessage(kind, TimeUtc: time).ToJson()));
    }
}
