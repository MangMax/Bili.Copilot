using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class CompactOverlayIntegrationTests
{
    [Theory]
    [InlineData(1, 420, 138, 248, 520)]
    [InlineData(1.5, 630, 207, 372, 780)]
    public void CustomSizesScaleWithDpiAndOnlyChangeQueueHeight(double scale, int width, int compact, int lyrics, int queue)
    {
        foreach (var (mode, expected) in new[] { (ListeningMiniMode.Compact, compact), (ListeningMiniMode.Lyrics, lyrics), (ListeningMiniMode.Queue, queue) })
        {
            Assert.Equal(new ListeningMiniLayout(mode, width, expected), ListeningMiniLayout.Create(mode, scale, 420, 520));
        }
    }

    private static readonly ListeningMiniLayout Compact = ListeningMiniLayout.Create(ListeningMiniMode.Compact, 1);
    private static readonly ListeningMiniLayout Queue = ListeningMiniLayout.Create(ListeningMiniMode.Queue, 1);
    private static readonly ListeningMiniLayout Lyrics = ListeningMiniLayout.Create(ListeningMiniMode.Lyrics, 1);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListeningModesKeepTheirSizeAndLeaveVideoGeometryIntact(bool autoFit)
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create(autoFit);
        using var _ = ratio;
        var ordinary = surface.Bounds;
        state.Compact = new(750, 80);
        state.PortraitCompact = new(940, 160);
        surface.BoundsApplied = presentation.GeometryChanged;
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(100, 100, 640, 360)
            : null;
        ratio.UpdateMedia(ratio.BeginMedia(), 1920, 1080);
        presentation.SetListeningLayout(Compact);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(100, 100, 388, 138), surface.Bounds);

        surface.Bounds = new(1500, 900, 388, 138);
        presentation.GeometryChanged();
        presentation.SetListeningLayout(Queue);
        Assert.Equal(new WindowRect(1500, 584, 388, 456), surface.Bounds);
        presentation.SetListeningLayout(Compact);
        Assert.Equal(new WindowRect(1500, 900, 388, 138), surface.Bounds);
        presentation.SetListeningLayout(Queue);
        ratio.UpdateMedia(ratio.BeginMedia(), 1080, 1920);
        Assert.Equal(new WindowRect(1500, 584, 388, 456), surface.Bounds);
        presentation.SetListeningLayout(Lyrics);
        Assert.Equal(new WindowRect(1500, 584, 388, 248), surface.Bounds);

        await presentation.RequestModeAsync(WindowPresentationMode.Ordinary);
        presentation.SetListeningLayout(null);
        Assert.Equal(ordinary, surface.Bounds);
        Assert.Equal(new WindowPoint(750, 80), state.Compact);
        Assert.Equal(new WindowPoint(940, 160), state.PortraitCompact);
    }

    [Fact]
    public async Task ListeningPositionsSurviveIndependentMovesAndReopening()
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var lifetime = ratio;
        surface.BoundsApplied = presentation.GeometryChanged;
        presentation.SetListeningLayout(Compact);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        surface.Bounds = new(0, 0, 388, 138);
        presentation.SetListeningLayout(Lyrics);
        surface.Bounds = new(240, 410, 388, 248);
        presentation.SetListeningLayout(Queue);
        surface.Bounds = new(950, 75, 388, 456);
        presentation.Close();

        using var nextRatio = new CompactOverlayRatio(new(() => true, _ => { }));
        var next = new FakeWindowSurface();
        var reopened = new PlayerWindowPresentation(next, state, nextRatio);
        reopened.SetListeningLayout(Compact);
        await reopened.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(0, 0, 388, 138), next.Bounds);
        reopened.SetListeningLayout(Queue);
        Assert.Equal(new WindowRect(950, 75, 388, 456), next.Bounds);
        reopened.SetListeningLayout(Lyrics);
        Assert.Equal(new WindowRect(240, 410, 388, 248), next.Bounds);
        reopened.SetListeningLayout(Compact);
        Assert.Equal(new WindowRect(0, 0, 388, 138), next.Bounds);
    }

    [Fact]
    public void SwitchingToListeningRestoresSeparateOrdinaryFramesAndMaximizedState()
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var lifetime = ratio;
        surface.BoundsApplied = presentation.GeometryChanged;
        var video = surface.Bounds;
        var listening = new WindowRect(260, 170, 910, 600);
        presentation.SetListeningLayout(Compact);
        surface.Bounds = listening;
        presentation.GeometryChanged();
        surface.Maximized = true;
        presentation.GeometryChanged();
        presentation.SetListeningLayout(null);
        Assert.False(surface.Maximized);
        Assert.Equal(video, surface.Bounds);
        Assert.Equal(video, state.Ordinary);
        presentation.SetListeningLayout(Compact);
        Assert.True(surface.Maximized);
        Assert.Equal(listening, state.ReadOrdinaryBounds(true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchingBetweenVideoAndListeningInPlacePreservesBothCompactFrames(bool autoFit)
    {
        var (surface, state, ratio, presentation) = PlayerWindowPresentationTestFactory.Create(autoFit);
        using var lifetime = ratio;
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(50, 50, 640, 360) : null;
        surface.BoundsApplied = presentation.GeometryChanged;
        ratio.UpdateMedia(ratio.BeginMedia(), 1920, 1080);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        var video = new WindowRect(720, 350, 640, 360);
        surface.Bounds = video;
        presentation.SetListeningLayout(Compact);
        surface.Bounds = new(130, 300, 388, 138);
        presentation.SetListeningLayout(null);
        Assert.Equal(video, surface.Bounds);
        Assert.Equal(new WindowPoint(720, 350), state.Compact);
        presentation.SetListeningLayout(Compact);
        Assert.Equal(new WindowRect(130, 300, 388, 138), surface.Bounds);
    }

    [Fact]
    public async Task ListeningUsesClientSizeAndKeepsTheExpandedWindowOnItsMonitor()
    {
        var (surface, _, ratio, presentation) = PlayerWindowPresentationTestFactory.Create();
        using var lifetime = ratio;
        surface.FrameWidth = 8;
        surface.FrameHeight = 12;
        surface.WorkArea = new(-1280, 0, 1280, 900);
        surface.PresenterBounds = mode => mode == WindowPresentationMode.CompactOverlay
            ? new WindowRect(-300, 720, 640, 360)
            : null;
        presentation.SetListeningLayout(Compact);
        await presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        Assert.Equal(new WindowRect(-396, 720, 388, 138), surface.ClientBounds);
        presentation.SetListeningLayout(Queue);
        Assert.Equal(new WindowRect(-396, 432, 396, 468), surface.Bounds);
    }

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
