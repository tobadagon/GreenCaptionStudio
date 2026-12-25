using System.Windows;
using CaptionStudio.App.Views;
using Xunit;

namespace CaptionStudio.Tests;

public sealed class ViewPlacementTests
{
    private static readonly Rect Full = new(10, 20, 1280, 820);
    private static readonly Rect Captions = new(30, 40, 360, 200);

    [Fact]
    public void RestoreThenSwitchUsesBothSavedPlaces()
    {
        var placement = new ViewPlacement();
        placement.Restore(Full, Captions);
        Assert.Equal(Captions, placement.Switch(true, Full));
        Assert.Equal(Full, placement.Switch(false, Captions));
    }

    [Fact]
    public void FirstEntryReturnsNull()
    {
        var placement = new ViewPlacement();
        Assert.Null(placement.Switch(true, Full));
    }

    [Fact]
    public void RemembersAndRestoresFullView()
    {
        var placement = new ViewPlacement();
        placement.Switch(true, Full);
        Assert.Equal(Full, placement.Switch(false, Captions));
    }

    [Fact]
    public void RemembersAndRestoresCaptionsOnlyView()
    {
        var placement = new ViewPlacement();
        placement.Switch(true, Full);
        placement.Switch(false, Captions);
        Assert.Equal(Captions, placement.Switch(true, Full));
    }

    [Fact]
    public void EmptyRectIsNotRemembered()
    {
        var placement = new ViewPlacement();
        placement.Switch(true, Full);
        placement.Switch(false, Rect.Empty);
        Assert.Null(placement.Switch(true, Full));
    }

    [Fact]
    public void EmptyRectDoesNotReplaceRememberedPlace()
    {
        var placement = new ViewPlacement();
        placement.Switch(true, Full);
        placement.Switch(false, Captions);
        Assert.Equal(Captions, placement.Switch(true, Rect.Empty));
        Assert.Equal(Full, placement.Switch(false, Rect.Empty));
    }
}
