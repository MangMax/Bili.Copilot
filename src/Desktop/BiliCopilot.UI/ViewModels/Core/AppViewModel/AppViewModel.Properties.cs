// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Player;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.WinUIKernel.Share.ViewModels;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 应用视图模型.
/// </summary>
public sealed partial class AppViewModel : ViewModelBase
{
    private readonly ILogger<AppViewModel> _logger;
    private readonly PlaybackSessionFactory<PlayerViewModel> _playerSessions;

    [ObservableProperty]
    public partial Window? ActivatedWindow { get; set; }

    [ObservableProperty]
    public partial bool IsInitialLoading { get; set; }

    public List<PlayerViewModel> Players { get; } = [];

    /// <summary>
    /// 播放活动变化事件（播放器增删或播放状态切换）.
    /// </summary>
    internal event EventHandler? PlaybackActivityChanged;

    /// <summary>
    /// 是否存在活动播放：连接中、缓冲、寻位或播放中；后台听视频也计入，避免效率模式误伤.
    /// </summary>
    internal bool HasActivePlayback
        => Players.Any(player => player.IsConnecting
            || player.Player?.PlaybackState is Richasy.MpvKernel.Core.Enums.MpvPlayerState.Playing
                or Richasy.MpvKernel.Core.Enums.MpvPlayerState.Buffering
                or Richasy.MpvKernel.Core.Enums.MpvPlayerState.Seeking);

    internal void NotifyPlaybackActivityChanged()
        => PlaybackActivityChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 已创建的窗口列表.
    /// </summary>
    public List<Window> Windows { get; } = new();

    /// <summary>
    /// FFmpeg 路径.
    /// </summary>
    public string FFmpegPath { get; private set; }

    /// <summary>
    /// 是否为 AMD 显卡.
    /// </summary>
    public bool? IsAmdGpu { get; private set; }

    /// <summary>
    /// 是否已关闭.
    /// </summary>
    public bool IsClosed { get; set; }
}
