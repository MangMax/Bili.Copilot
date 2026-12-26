// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class WindowPlacementTests
{
    [Fact]
    public void FirstLaunchFitsBothDimensionsOnASmallScaledDisplay()
    {
        var rect = WindowRect.Restore(default, new(0, 0, 1366, 728), default, 1280, 760, 1.25);
        Assert.Equal(new WindowRect(0, 10, 1366, 708), rect);
    }

    [Fact]
    public void PartiallyOffscreenPositionCentersWithinTheSavedDisplay()
    {
        var rect = WindowRect.Restore(new(1920, 0), new(0, 0, 1920, 1040), new(3000, 200), 1280, 760, 1.25);
        Assert.Equal(new WindowRect(2080, 45, 1600, 950), rect);
    }

    [Theory]
    [InlineData(2800, 300)]
    [InlineData(920, 291)]
    [InlineData(921, 290)]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void GalleryRecoversAfterUnplugOrAnOverhangingEdge(int left, int top)
    {
        var rect = WindowRect.Restore(default, new(0, 0, 1920, 1040), new(left, top), 800, 600, 1.25);
        Assert.Equal(new WindowRect(460, 145, 1000, 750), rect);
    }

    [Fact]
    public void ValidPositionOnALeftDisplayRemainsUnchanged()
    {
        var rect = WindowRect.Restore(new(-1920, -160), new(48, 0, 1872, 1080), new(-1700, -110), 800, 600, 1.5);
        Assert.Equal(new WindowRect(-1700, -110, 1200, 900), rect);
    }

    [Fact]
    public void CenteringAccountsForNegativeCoordinatesAndLeftTaskbar()
    {
        var rect = WindowRect.Restore(new(-1920, -160), new(48, 0, 1872, 1080), new(-1910, 0), 800, 600, 1.5);
        Assert.Equal(new WindowRect(-1536, -70, 1200, 900), rect);
    }

    [Fact]
    public void LargerScaleOnDestinationMonitorCanInvalidateAnOtherwiseValidPosition()
    {
        var origin = new WindowPoint(1920, 0);
        var work = new WindowRect(0, 40, 1920, 1040);
        var saved = new WindowPoint(2900, 320);
        Assert.Equal(new WindowRect(2900, 320, 800, 600), WindowRect.Restore(origin, work, saved, 800, 600, 1));
        Assert.Equal(new WindowRect(2280, 110, 1200, 900), WindowRect.Restore(origin, work, saved, 800, 600, 1.5));
    }
}
