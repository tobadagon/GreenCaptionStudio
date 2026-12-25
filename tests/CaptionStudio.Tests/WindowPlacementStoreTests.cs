using System.IO;
using System.Windows;
using CaptionStudio.App.Views;
using Xunit;

namespace CaptionStudio.Tests;

public sealed class WindowPlacementStoreTests
{
    private static readonly Rect Screens = new(0, 0, 1920, 1080);
    private static readonly Size Minimum = new(1080, 640);

    [Fact]
    public void SaveAndLoadRoundTrips()
    {
        WithTempFolder(folder =>
        {
            var store = new WindowPlacementStore(Path.Combine(folder, "window.json"));
            var saved = new SavedPlacement(
                new SavedWindow(10, 20, 1280, 820),
                new SavedWindow(30, 40, 360, 200),
                true);
            store.Save(saved);
            Assert.Equal(saved, store.Load());
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        });
    }

    [Fact]
    public void MissingFileReturnsNull()
    {
        WithTempFolder(folder =>
            Assert.Null(new WindowPlacementStore(Path.Combine(folder, "window.json")).Load()));
    }

    [Fact]
    public void DamagedFileReturnsNull()
    {
        WithTempFolder(folder =>
        {
            var path = Path.Combine(folder, "window.json");
            File.WriteAllText(path, "not json");
            Assert.Null(new WindowPlacementStore(path).Load());
        });
    }

    [Fact]
    public void FolderPathDoesNotThrowOrLeaveTemporaryFile()
    {
        WithTempFolder(folder =>
        {
            var path = Path.Combine(folder, "window.json");
            Directory.CreateDirectory(path);
            var store = new WindowPlacementStore(path);
            Assert.Null(store.Load());
            store.Save(new SavedPlacement(null, null, false));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        });
    }

    [Fact]
    public void FitKeepsAndMovesBoundsInsideScreens()
    {
        Assert.Equal(
            new Rect(10, 20, 1280, 820),
            WindowPlacementStore.Fit(new SavedWindow(10, 20, 1280, 820), Minimum, Screens));
        Assert.Equal(
            new Rect(640, 20, 1280, 820),
            WindowPlacementStore.Fit(new SavedWindow(1000, 20, 1280, 820), Minimum, Screens));

        var negativeScreens = new Rect(-1920, 0, 1920, 1080);
        Assert.Equal(
            new Rect(-1920, 20, 1280, 820),
            WindowPlacementStore.Fit(new SavedWindow(-2000, 20, 1280, 820), Minimum, negativeScreens));
    }

    [Fact]
    public void FitClampsSizeAndRejectsInvalidValues()
    {
        Assert.Equal(
            new Rect(0, 0, 1920, 1080),
            WindowPlacementStore.Fit(new SavedWindow(0, 0, 3000, 2000), Minimum, Screens));
        Assert.Equal(
            new Rect(10, 20, 1080, 640),
            WindowPlacementStore.Fit(new SavedWindow(10, 20, 100, 100), Minimum, Screens));
        Assert.Null(WindowPlacementStore.Fit(
            new SavedWindow(double.NaN, 20, 1280, 820), Minimum, Screens));
        Assert.Null(WindowPlacementStore.Fit(
            new SavedWindow(0, 0, 0, 820), Minimum, Screens));
        Assert.Null(WindowPlacementStore.Fit(null, Minimum, Screens));
    }

    private static void WithTempFolder(Action<string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "CaptionStudio.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            test(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
