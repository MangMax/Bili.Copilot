// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Danmaku;

/// <summary>
/// One danmaku event for the mpv/libass embedded renderer. Mode follows the
/// bilibili protocol numbering: 1 rolling, 4 bottom, 5 top, 6 reverse rolling, 7 advanced.
/// </summary>
/// <param name="Start">Timeline position in seconds.</param>
/// <param name="Mode">Bilibili danmaku mode number.</param>
/// <param name="FontSize">Base font size in DIPs before style scaling.</param>
/// <param name="Text">Danmaku text.</param>
/// <param name="Color">Packed 0xRRGGBB color.</param>
internal sealed record MpvAssDanmakuItem(double Start, int Mode, double FontSize, string Text, uint Color)
{
    internal double StartX { get; init; }
    internal double StartY { get; init; }
    internal double EndX { get; init; }
    internal double EndY { get; init; }
    internal bool IsStartXRelative { get; init; }
    internal bool IsStartYRelative { get; init; }
    internal bool IsEndXRelative { get; init; }
    internal bool IsEndYRelative { get; init; }
    internal byte StartAlpha { get; init; } = byte.MaxValue;
    internal byte EndAlpha { get; init; } = byte.MaxValue;
    internal ulong DurationMs { get; init; }
    internal ulong TranslationDurationMs { get; init; }
    internal ulong TranslationDelayMs { get; init; }
    internal double RotateZ { get; init; }
    internal double RotateY { get; init; }
    internal bool HasOutline { get; init; } = true;
    internal bool KeepDefinedFontSize { get; init; }
    internal string? FontFamily { get; init; }
}

/// <summary>
/// Style snapshot for one ASS build. SpeedScale is the fully composed rolling
/// speed multiplier (user speed x playback rate) applied to the Win2D-aligned
/// base speed of 100 DIPs per second per speed unit.
/// </summary>
internal sealed record MpvAssDanmakuStyle(
    string FontFamily,
    double FontScale,
    bool Bold,
    double Opacity,
    double Outline,
    double Area,
    double SpeedScale,
    bool Rolling,
    bool Top,
    bool Bottom,
    bool Limit,
    double PanelWidth,
    double PanelHeight,
    double RasterizationScale);
