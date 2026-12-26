// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.UI.Windowing;
using Windows.Graphics;
using WinUIEx;

namespace BiliCopilot.UI.Toolkits;

internal static class WindowPlacement
{
    public static (DisplayArea Display, double Scale) Restore(WindowEx window, PointInt32 saved, double width, double height)
    {
        var display = DisplayArea.GetFromPoint(saved, DisplayAreaFallback.Primary) ?? DisplayArea.Primary;
        var outer = display.OuterBounds;
        var work = display.WorkArea;
        var minWidth = window.MinWidth;
        var minHeight = window.MinHeight;
        var scale = Math.Max(1, window.GetDpiForWindow() / 96d);
        Apply(scale);

        // The new window may have been created on a different monitor.
        var targetScale = Math.Max(1, window.GetDpiForWindow() / 96d);
        if (targetScale != scale)
        {
            Apply(targetScale);
        }

        return (display, targetScale);

        void Apply(double dpiScale)
        {
            var rect = WindowRect.Restore(new(outer.X, outer.Y), new(work.X, work.Y, work.Width, work.Height),
                new(saved.X, saved.Y), Math.Max(minWidth, width), Math.Max(minHeight, height), dpiScale);
            window.MinWidth = Math.Min(minWidth, rect.Width / dpiScale);
            window.MinHeight = Math.Min(minHeight, rect.Height / dpiScale);
            window.AppWindow.MoveAndResize(new RectInt32(rect.X, rect.Y, rect.Width, rect.Height));
        }
    }
}
