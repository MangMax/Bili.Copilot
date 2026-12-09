// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Models.Constants;

public enum DanmakuRendererType
{
    DirectX,

    Win2D,

    /// <summary>
    /// mpv/libass 内嵌引擎：弹幕构建为 ASS 字幕挂载 mpv 次字幕轨，
    /// 随视频帧合成，无 XAML/合成线程开销，低功耗设备更省电.
    /// </summary>
    Mpv,
}
