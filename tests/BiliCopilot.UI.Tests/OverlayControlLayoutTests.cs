using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class OverlayControlLayoutTests
{
    [Theory]
    [InlineData(false, 1280, 720, OverlayControlMode.Fill)]
    [InlineData(false, 270, 500, OverlayControlMode.Fill)]
    [InlineData(true, 640, 360, OverlayControlMode.CompactLandscape)]
    [InlineData(true, 360, 360, OverlayControlMode.CompactLandscape)]
    [InlineData(true, 270, 500, OverlayControlMode.CompactPortrait)]
    [InlineData(true, 0, 500, OverlayControlMode.CompactLandscape)]
    [InlineData(true, double.NaN, 500, OverlayControlMode.CompactLandscape)]
    public void WindowModeAndClientShapeSelectPresentation(bool compact, double width, double height, object expected)
        => Assert.Equal((OverlayControlMode)expected, ResolveMode(compact, width, height));

    [Theory]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, true, OverlayControlMode.Default, true)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineCollection, true, OverlayControlMode.Default, true)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, false, OverlayControlMode.Fill, true)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineVideo, true, OverlayControlMode.Fill, false)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.Live, true, OverlayControlMode.Fill, false)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.OnlineVideo, true, OverlayControlMode.FullScreen, false)]
    [InlineData(OverlayWindowMode.Compact, OverlayMediaKind.OfflineCollection, true, OverlayControlMode.CompactPortrait, false)]
    public void PresenterAndPreferenceSelectOneLayout(object window, object media, bool prefersDetails, object mode, bool canToggle)
    {
        var presentation = OverlayControlLayout.Resolve(new((OverlayWindowMode)window, (OverlayMediaKind)media,
            prefersDetails, 400, 600, true, false, 400, 450));
        Assert.Equal((OverlayControlMode)mode, presentation.Mode);
        Assert.Equal(canToggle, presentation.CanToggleLayout);
    }

    [Theory]
    [InlineData(700, "DefaultNarrowState", false)]
    [InlineData(900, "DefaultNarrowState", true)]
    [InlineData(600, "DefaultMinimumWidthState", false)]
    [InlineData(1200, "DefaultWideState", true)]
    public void DefaultLayoutUsesItsOwnWidthProfile(double width, string state, bool showsTime)
    {
        var presentation = OverlayControlLayout.Resolve(new(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo,
            true, width, 900, true, false, 400, 450));
        var transport = OverlayControlLayout.ResolveTransport(presentation, width);
        Assert.Equal(state, transport.Controls);
        Assert.Equal(showsTime, transport.ShowsDetailsTime);
    }

    [Theory]
    [InlineData(1200, 900, 0)]
    [InlineData(1300, 900, 450)]
    [InlineData(1030, 700, 410)]
    [InlineData(1010, 700, 0)]
    public void SidebarFitsTheDefaultLayout(double width, double height, double expected)
    {
        var presentation = OverlayControlLayout.Resolve(new(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo,
            true, width, height, true, false, 400, 450));
        Assert.Equal(expected, presentation.SidebarWidth);
        Assert.Equal(expected > 0, presentation.CanShowSidebar);
        Assert.Equal(expected > 0 ? OverlaySidebarContent.OnlineDetails : OverlaySidebarContent.None, presentation.SidebarContent);
    }

    [Theory]
    [InlineData(OverlayMediaKind.OnlineVideo, true, OverlaySidebarContent.OnlineDetails, OverlayFooter.DanmakuComposer)]
    [InlineData(OverlayMediaKind.OnlineVideo, false, OverlaySidebarContent.OnlineDetails, OverlayFooter.Spacing)]
    [InlineData(OverlayMediaKind.OfflineCollection, true, OverlaySidebarContent.OfflinePlaylist, OverlayFooter.Spacing)]
    [InlineData(OverlayMediaKind.OfflineCollection, false, OverlaySidebarContent.OfflinePlaylist, OverlayFooter.Spacing)]
    public void DefaultLayoutRoutesSidebarAndFooterIndependently(object media, bool hasDanmaku, object sidebar, object footer)
    {
        var request = new OverlayLayoutRequest(OverlayWindowMode.Overlapped, (OverlayMediaKind)media,
            true, 1600, 900, hasDanmaku, false, 400, 450);
        var open = OverlayControlLayout.Resolve(request);
        var closed = OverlayControlLayout.Resolve(request with { SidebarHidden = true });

        Assert.Equal((OverlaySidebarContent)sidebar, open.SidebarContent);
        Assert.Equal((OverlayFooter)footer, open.Footer);
        Assert.Equal(hasDanmaku, open.HasDanmaku);
        Assert.False(open.HasFloatingPanel);
        Assert.Equal(OverlaySidebarContent.None, closed.SidebarContent);
        Assert.Equal(0, closed.SidebarWidth);
        Assert.True(closed.CanShowSidebar);
        Assert.Equal(open.Footer, closed.Footer);
    }

    [Theory]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.Live, OverlaySidebarContent.LiveChat)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineCollection, OverlaySidebarContent.OfflinePlaylist)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineVideo, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.OnlineVideo, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.Live, OverlaySidebarContent.LiveChat)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.OfflineCollection, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.Compact, OverlayMediaKind.OnlineVideo, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.Compact, OverlayMediaKind.OfflineCollection, OverlaySidebarContent.None)]
    public void EdgeToEdgeLayoutsRouteFloatingSidebarIndependently(object window, object media, object floatingSidebar)
    {
        var layout = OverlayControlLayout.Resolve(new((OverlayWindowMode)window, (OverlayMediaKind)media,
            false, 1600, 900, true, false, 400, 450));

        Assert.Equal(OverlayFooter.None, layout.Footer);
        Assert.Equal(OverlaySidebarContent.None, layout.SidebarContent);
        Assert.False(layout.CanShowSidebar);
        Assert.Equal((OverlaySidebarContent)floatingSidebar, layout.FloatingSidebarContent);
    }

    [Fact]
    public void LeavingPortraitRestoresTheNormalWidthProfile()
    {
        Assert.Equal("CompactPortraitLayout", ResolveTransport(true, 360, 640).Layout);
        Assert.Equal("WideState", ResolveTransport(false, 1600, 900).Controls);
        Assert.Equal("CompactControlsLayout", ResolveTransport(true, 640, 360).Layout);
        Assert.Equal("CompactControlsLayout", ResolveTransport(false, 640, 360).Layout);
    }

    [Theory]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, 899, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, 900, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, 1099, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OnlineVideo, 1100, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.Live, 1000, OverlaySidebarContent.LiveChat)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineCollection, 1000, OverlaySidebarContent.OfflinePlaylist)]
    [InlineData(OverlayWindowMode.Overlapped, OverlayMediaKind.OfflineVideo, 1000, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.OnlineVideo, 1000, OverlaySidebarContent.OnlineDetails)]
    [InlineData(OverlayWindowMode.FullScreen, OverlayMediaKind.OfflineCollection, 1000, OverlaySidebarContent.None)]
    [InlineData(OverlayWindowMode.Compact, OverlayMediaKind.OnlineVideo, 640, OverlaySidebarContent.None)]
    public void FloatingSidebarUsesExactlyOneEntryAtEachWidth(object window, object media, double width, object overflowSidebar)
    {
        var presentation = OverlayControlLayout.Resolve(new((OverlayWindowMode)window, (OverlayMediaKind)media,
            false, width, 700, true, false, 400, 450));
        var transport = OverlayControlLayout.ResolveTransport(presentation, width);

        Assert.Equal((OverlaySidebarContent)overflowSidebar, transport.OverflowSidebar);
        var hasOverflowEntry = transport.OverflowSidebar != OverlaySidebarContent.None;
        var hasWidgetEntry = transport.ShowsMediaWidget && presentation.HasFloatingPanel;
        Assert.Equal(presentation.HasFloatingPanel, hasOverflowEntry ^ hasWidgetEntry);
        Assert.True(!hasOverflowEntry || transport.ShowsOverflow);
    }

    [Theory]
    [InlineData(OverlayControlMode.CompactPortrait, 255, 200, true)]
    [InlineData(OverlayControlMode.CompactLandscape, 255, 200, false)]
    [InlineData(OverlayControlMode.Fill, 255, 200, false)]
    [InlineData(OverlayControlMode.CompactPortrait, 120, 450, true)]
    [InlineData(OverlayControlMode.Fill, 120, 450, true)]
    [InlineData(OverlayControlMode.CompactPortrait, 120, 200, false)]
    [InlineData(OverlayControlMode.CompactPortrait, -1, 450, false)]
    [InlineData(OverlayControlMode.CompactPortrait, 280, 450, false)]
    public void OnlyVisibleControlRegionsKeepTheOverlayAwake(object mode, double x, double y, bool expected)
        => Assert.Equal(expected, OverlayControlLayout.Contains((OverlayControlMode)mode, 270, 500, x, y));

    private static OverlayControlMode ResolveMode(bool compact, double width, double height)
        => ResolvePresentation(compact, width, height).Mode;

    private static OverlayTransportLayout ResolveTransport(bool compact, double width, double height)
        => OverlayControlLayout.ResolveTransport(ResolvePresentation(compact, width, height), width);

    private static OverlayPresentation ResolvePresentation(bool compact, double width, double height)
        => OverlayControlLayout.Resolve(new(compact ? OverlayWindowMode.Compact : OverlayWindowMode.Overlapped,
            OverlayMediaKind.OnlineVideo, false, width, height, true, false, 400, 450));
}
