using CaptionStudio.App.Models;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for the value semantics of <see cref="CaptionSnapshot"/>. None of
/// these tests touch the real system.
/// </summary>
public class CaptionSnapshotTests
{
    [Fact]
    public void CaptionSnapshot_KeepsItsValues()
    {
        var observedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var snapshot = new CaptionSnapshot("worker-1", "hello world", observedAt);

        Assert.Equal("worker-1", snapshot.WorkerId);
        Assert.Equal("hello world", snapshot.Text);
        Assert.Equal(observedAt, snapshot.ObservedAtUtc);
    }

    [Fact]
    public void CaptionSnapshot_EqualValuesAreEqual_DifferentTextIsNot()
    {
        var observedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        var first = new CaptionSnapshot("worker-1", "hello world", observedAt);
        var same = new CaptionSnapshot("worker-1", "hello world", observedAt);
        var different = new CaptionSnapshot("worker-1", "goodbye world", observedAt);

        Assert.Equal(first, same);
        Assert.NotEqual(first, different);
    }
}