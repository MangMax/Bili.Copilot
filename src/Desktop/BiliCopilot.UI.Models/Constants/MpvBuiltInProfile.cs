// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Models.Constants;

/// <summary>
/// mpv 内置配置档位.
/// </summary>
public enum MpvBuiltInProfile
{
    /// <summary>
    /// 高质量（mpv 默认渲染链）.
    /// </summary>
    HighQuality = 0,

    /// <summary>
    /// 快速轻量渲染（profile=fast）.
    /// </summary>
    Fast = 1,

    /// <summary>
    /// 按硬件能力自动选择：低显存或软件适配器用 fast，其余保持高质量.
    /// </summary>
    Auto = 2,
}
