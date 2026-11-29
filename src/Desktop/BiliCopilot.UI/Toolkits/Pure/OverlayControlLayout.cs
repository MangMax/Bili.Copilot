// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal enum OverlayControlMode
{
    Fill,
    CompactLandscape,
    CompactPortrait,
    Default,
    FullScreen,
}

internal enum OverlayWindowMode
{
    Other,
    Overlapped,
    Compact,
    FullScreen,
}

internal enum OverlayMediaKind
{
    None,
    OnlineVideo,
    Live,
    OfflineVideo,
    OfflineCollection,
}

internal enum OverlaySidebarContent
{
    None,
    OnlineDetails,
    LiveChat,
    OfflinePlaylist,
}

internal enum OverlayFooter
{
    None,
    Spacing,
    DanmakuComposer,
}

internal readonly record struct OverlayLayoutRequest(
    OverlayWindowMode Window,
    OverlayMediaKind Media,
    bool PrefersDefault,
    double Width,
    double Height,
    bool HasDanmaku,
    bool SidebarHidden,
    double SidebarMinimumWidth,
    double SidebarPreferredWidth);

internal readonly record struct OverlayPresentation(
    OverlayControlMode Mode,
    bool CanToggleLayout,
    OverlaySidebarContent FloatingSidebarContent,
    bool HasDanmaku,
    OverlayFooter Footer,
    OverlaySidebarContent SidebarContent,
    double SidebarWidth,
    bool CanShowSidebar)
{
    public bool UsesDefaultLayout => Mode == OverlayControlMode.Default;

    public bool IsCompact => Mode is OverlayControlMode.CompactLandscape or OverlayControlMode.CompactPortrait;

    public bool IsFullScreen => Mode == OverlayControlMode.FullScreen;

    public bool UsesWindowedChrome => Mode is OverlayControlMode.Default or OverlayControlMode.Fill;

    public bool HasFloatingPanel => FloatingSidebarContent != OverlaySidebarContent.None;
}

internal readonly record struct OverlayTransportLayout(
    string Layout,
    string Controls,
    bool ShowsDetailsTime,
    bool ShowsMediaWidget = false,
    bool HasOverflowActions = false,
    bool ShowsSettingsInOverflow = false,
    OverlaySidebarContent OverflowSidebar = OverlaySidebarContent.None)
{
    public bool ShowsOverflow => HasOverflowActions || OverflowSidebar != OverlaySidebarContent.None;
}

/// <summary>Routes each playback context to a window layout and its available surfaces.</summary>
internal static class OverlayControlLayout
{
    private const double MinimumVideoWidth = 620;
    private const double SidebarAspectRatio = 4d / 3;

    public static OverlayPresentation Resolve(OverlayLayoutRequest request)
    {
        var canToggleLayout = request.Window == OverlayWindowMode.Overlapped
            && request.Media is OverlayMediaKind.OnlineVideo or OverlayMediaKind.OfflineCollection;
        var mode = request.Window switch
        {
            OverlayWindowMode.Compact when double.IsFinite(request.Width) && double.IsFinite(request.Height)
                && request.Width > 0 && request.Height > request.Width
                => OverlayControlMode.CompactPortrait,
            OverlayWindowMode.Compact => OverlayControlMode.CompactLandscape,
            OverlayWindowMode.FullScreen => OverlayControlMode.FullScreen,
            _ when canToggleLayout && request.PrefersDefault => OverlayControlMode.Default,
            _ => OverlayControlMode.Fill,
        };

        if (mode != OverlayControlMode.Default)
        {
            var floatingSidebar = (mode, request.Media) switch
            {
                (OverlayControlMode.Fill or OverlayControlMode.FullScreen, OverlayMediaKind.OnlineVideo)
                    => OverlaySidebarContent.OnlineDetails,
                (OverlayControlMode.Fill or OverlayControlMode.FullScreen, OverlayMediaKind.Live)
                    => OverlaySidebarContent.LiveChat,
                (OverlayControlMode.Fill, OverlayMediaKind.OfflineCollection) => OverlaySidebarContent.OfflinePlaylist,
                _ => OverlaySidebarContent.None,
            };
            return new(mode, canToggleLayout, floatingSidebar, request.HasDanmaku,
                OverlayFooter.None, OverlaySidebarContent.None, 0, false);
        }

        var footer = request.Media == OverlayMediaKind.OnlineVideo && request.HasDanmaku
            ? OverlayFooter.DanmakuComposer
            : OverlayFooter.Spacing;
        var availableWidth = request.Width - MinimumVideoWidth;
        var canShowSidebar = request.Width > request.Height * SidebarAspectRatio && availableWidth >= request.SidebarMinimumWidth;
        var sidebarWidth = canShowSidebar && !request.SidebarHidden
            ? Math.Clamp(request.SidebarPreferredWidth, request.SidebarMinimumWidth, availableWidth) : 0;
        var sidebarContent = sidebarWidth <= 0 ? OverlaySidebarContent.None
            : request.Media == OverlayMediaKind.OnlineVideo ? OverlaySidebarContent.OnlineDetails
            : OverlaySidebarContent.OfflinePlaylist;
        return new(mode, canToggleLayout, OverlaySidebarContent.None, request.HasDanmaku, footer, sidebarContent, sidebarWidth, canShowSidebar);
    }

    public static OverlayTransportLayout ResolveTransport(OverlayPresentation presentation, double width)
    {
        OverlayTransportLayout layout = presentation.Mode switch
        {
            OverlayControlMode.CompactPortrait => new("CompactPortraitLayout", "CompactPortraitState", false, HasOverflowActions: true),
            OverlayControlMode.CompactLandscape => new("CompactControlsLayout", "NarrowState", false, HasOverflowActions: true),
            OverlayControlMode.Default => new("DefaultLayout", width switch
            {
                < 650 => "DefaultMinimumWidthState",
                < 1100 => "DefaultNarrowState",
                _ => "DefaultWideState",
            }, width >= 740, HasOverflowActions: width < 1100, ShowsSettingsInOverflow: width < 650),
            OverlayControlMode.Fill or OverlayControlMode.FullScreen => width switch
            {
                _ when width < (presentation.HasDanmaku ? 900 : 760)
                    => new("CompactControlsLayout", "NarrowState", false, HasOverflowActions: true),
                < 1100 => new("OverlayWithoutCardLayout", "MediumState", false),
                < 1280 => new("OverlayLayout", "BelowWideState", false, ShowsMediaWidget: true),
                _ => new("OverlayLayout", "WideState", false, ShowsMediaWidget: true),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(presentation), presentation.Mode, null),
        };

        return layout.ShowsMediaWidget ? layout : layout with { OverflowSidebar = presentation.FloatingSidebarContent };
    }

    public static bool Contains(OverlayControlMode mode, double width, double height, double x, double y)
        => double.IsFinite(width) && double.IsFinite(height) && double.IsFinite(x) && double.IsFinite(y)
            && width > 0 && height > 0 && x >= 0 && y >= 0 && x <= width && y <= height
            && (y >= height - 160 || (mode == OverlayControlMode.CompactPortrait && x >= width - 56));
}
