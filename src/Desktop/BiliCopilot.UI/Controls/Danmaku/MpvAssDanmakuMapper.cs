// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;

namespace BiliCopilot.UI.Controls.Danmaku;

/// <summary>
/// Converts package danmaku items into the ASS pipeline representation.
/// Separated from the records so the ASS builder stays free of renderer-package types.
/// </summary>
internal static class MpvAssDanmakuMapper
{
    /// <summary>
    /// Converts one parsed danmaku item. The mode enum values do not carry the
    /// bilibili protocol numbering, so map them explicitly.
    /// </summary>
    internal static MpvAssDanmakuItem From(DanmakuItem item)
        => new(item.StartMs / 1000d, ModeNumber(item.Mode), item.BaseFontSize, item.Text,
            ((uint)item.TextColor.R << 16) | ((uint)item.TextColor.G << 8) | item.TextColor.B)
        {
            StartX = item.StartX,
            StartY = item.StartY,
            EndX = item.EndX,
            EndY = item.EndY,
            // Like Win2D's initializer, classify each axis independently; 0 and 1 are relative.
            IsStartXRelative = item.StartX is >= 0 and <= 1,
            IsStartYRelative = item.StartY is >= 0 and <= 1,
            IsEndXRelative = item.EndX is >= 0 and <= 1,
            IsEndYRelative = item.EndY is >= 0 and <= 1,
            StartAlpha = item.StartAlpha,
            EndAlpha = item.EndAlpha,
            DurationMs = item.DurationMs,
            TranslationDurationMs = item.TranslationDurationMs,
            TranslationDelayMs = item.TranslationDelayMs,
            RotateZ = item.RotateZ,
            RotateY = item.RotateY,
            HasOutline = item.HasOutline,
            KeepDefinedFontSize = item.KeepDefinedFontSize,
            FontFamily = item.FontFamilyName,
        };

    private static int ModeNumber(DanmakuMode mode)
        => mode switch
        {
            DanmakuMode.Rolling => 1,
            DanmakuMode.Bottom => 4,
            DanmakuMode.Top => 5,
            DanmakuMode.ReverseRolling => 6,
            DanmakuMode.Advanced => 7,
            _ => 0,
        };
}
