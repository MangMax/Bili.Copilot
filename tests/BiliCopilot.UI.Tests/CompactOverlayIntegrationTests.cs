using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class CompactOverlayIntegrationTests
{
    [Fact]
    public async Task DraggedLandscapeAndPortraitPositionsAreRestoredWhenSwitchingAndReopening()
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var _ = ratio;
        surface.BoundsApplied = presentation.GeometryChanged;
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(100, 100, 640, 360)
            : null;
        ratio.UpdateMedia(ratio.BeginMedia(), 1920, 1080);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        surface.Bounds = new(700, 200, 640, 360);
        presentation.GeometryChanged();

        ratio.UpdateMedia(ratio.BeginMedia(), 1080, 1920);
        surface.Bounds = new(200, 300, 360, 640);
        presentation.GeometryChanged();

        ratio.UpdateMedia(ratio.BeginMedia(), 1920, 1080);
        Assert.Equal(new WindowRect(700, 200, 640, 360), surface.Bounds);

        ratio.UpdateMedia(ratio.BeginMedia(), 1080, 1920);
        Assert.Equal(new WindowRect(200, 300, 360, 640), surface.Bounds);
        surface.Bounds = new(250, 320, 360, 640);
        presentation.Close();

        using var reopenedRatio = new CompactOverlayRatio(new(() => true, _ => { }));
        var reopenedSurface = new FakeWindowSurface { PresenterBounds = surface.PresenterBounds };
        var reopenedPresentation = new PlayerWindowPresentation(reopenedSurface, state, reopenedRatio);
        await reopenedPresentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(700, 200, 640, 360), reopenedSurface.Bounds);

        reopenedRatio.UpdateMedia(reopenedRatio.BeginMedia(), 1080, 1920);
        Assert.Equal(new WindowRect(250, 320, 360, 640), reopenedSurface.Bounds);

        await reopenedPresentation.RequestModeAsync(WindowPresentationMode.Ordinary);
        await reopenedPresentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(250, 320, 360, 640), reopenedSurface.Bounds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RememberedPortraitPositionIsUsedWhetherDimensionsArriveBeforeOrAfterEntry(bool dimensionsKnown)
    {
        var surface = new FakeWindowSurface();
        var state = new FakeWindowStateStore { Compact = new(900, 300), PortraitCompact = new(600, 200) };
        using var ratio = new CompactOverlayRatio(new(() => true, _ => { }));
        var presentation = new PlayerWindowPresentation(surface, state, ratio);
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(surface.Bounds.X, surface.Bounds.Y, 640, 360)
            : null;
        var media = ratio.BeginMedia();
        if (dimensionsKnown)
        {
            ratio.UpdateMedia(media, 1080, 1920);
        }

        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);

        Assert.Empty(surface.VisibleGeometry);
        if (!dimensionsKnown)
        {
            ratio.UpdateMedia(media, 1080, 1920);
        }

        Assert.Equal(new WindowRect(600, 200, 360, 640), surface.Bounds);
        Assert.Equal(new WindowPoint(900, 300), state.Compact);

        await presentation.RequestModeAsync(WindowPresentationMode.Ordinary);

        Assert.Equal(new WindowRect(100, 100, 1100, 700), surface.Bounds);
        Assert.Equal(new WindowPoint(600, 200), state.PortraitCompact);
    }

    [Fact]
    public async Task SwitchingAnUnmovedWindowKeepsTheOtherWindowsLastDraggedPosition()
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var _ = ratio;
        state.Compact = new(100, 120);
        state.PortraitCompact = new(220, 300);
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(100, 100, 640, 360)
            : null;
        var otherSurface = new FakeWindowSurface { PresenterBounds = surface.PresenterBounds };
        using var otherRatio = new CompactOverlayRatio(new(() => true, _ => { }));
        var otherPresentation = new PlayerWindowPresentation(otherSurface, state, otherRatio);

        ratio.UpdateMedia(ratio.BeginMedia(), 1920, 1080);
        otherRatio.UpdateMedia(otherRatio.BeginMedia(), 1920, 1080);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        await otherPresentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        otherSurface.Bounds = new(900, 400, 640, 360);
        otherPresentation.GeometryChanged();

        ratio.UpdateMedia(ratio.BeginMedia(), 1080, 1920);

        Assert.Equal(new WindowRect(220, 300, 360, 640), surface.Bounds);
        Assert.Equal(new WindowPoint(900, 400), state.Compact);
    }

    [Fact]
    public async Task CompactCloseRemembersVisibleNegativeCoordinatesButIgnoresMinimizedBounds()
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var _ = ratio;
        surface.WorkArea = new(-11520, 0, 3840, 2160);
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(-10800, 100, 640, 360)
            : null;

        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        surface.Bounds = new(-11000, 200, 640, 360);
        presentation.Close();
        Assert.Equal(new WindowPoint(-11000, 200), state.Compact);

        var reopenedSurface = new FakeWindowSurface { WorkArea = surface.WorkArea, PresenterBounds = surface.PresenterBounds };
        using var reopenedRatio = new CompactOverlayRatio(new(() => true, _ => { }));
        var reopened = new PlayerWindowPresentation(reopenedSurface, state, reopenedRatio);
        await reopened.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(-11000, 200, 640, 360), reopenedSurface.Bounds);

        reopenedSurface.IsMinimized = true;
        reopenedSurface.Bounds = new(-32000, -32000, 160, 28);
        reopened.Close();
        Assert.Equal(new WindowPoint(-11000, 200), state.Compact);
    }
}
