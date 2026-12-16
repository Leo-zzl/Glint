using Glint.Core;
using Xunit;

namespace Glint.Tests;

public class HudPlacementTests
{
    private static readonly ScreenRect Work = new(0, 0, 1920, 1040);

    [Fact]
    public void PlacesBelowByDefault()
    {
        var r = HudPlacement.Resolve(new(100, 500, 400, 40), new(110, 505, 60, 30), false, 300, 30, Work, null, HudPositionPreference.Auto, 4);
        Assert.Equal((100d, 544d, false), (r.X, r.Y, r.Flipped));
    }

    [Fact]
    public void FlipsAboveNearBottomEdge()
    {
        var r = HudPlacement.Resolve(new(100, 1000, 400, 40), new(110, 1005, 60, 30), false, 300, 30, Work, null, HudPositionPreference.Auto, 4);
        Assert.Equal(966d, r.Y);
        Assert.True(r.Flipped);
    }

    [Fact]
    public void GoesAboveWhenCandidateBarIsAboveCaret()
    {
        var caret = new ScreenRect(120, 600, 2, 20);
        var r = HudPlacement.Resolve(new(100, 540, 400, 40), new(110, 545, 60, 30), false, 300, 30, Work, caret, HudPositionPreference.Auto, 4);
        Assert.Equal(506d, r.Y);
    }

    [Fact]
    public void VerticalListsGoToTheSideAndClampHorizontally()
    {
        var r = HudPlacement.Resolve(new(1700, 300, 150, 300), new(1700, 340, 150, 30), true, 300, 30, Work, null, HudPositionPreference.Auto, 4);
        Assert.Equal(1396d, r.X);
        Assert.Equal(340d, r.Y);
        var clamped = HudPlacement.Resolve(new(1800, 500, 100, 40), new(1800, 505, 60, 30), false, 300, 30, Work, null, HudPositionPreference.Auto, 4);
        Assert.Equal(1620d, clamped.X);
    }
}
