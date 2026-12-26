// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Richasy.BiliKernel.Bili.Moment;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 动态页面视图模型.
/// </summary>
public sealed partial class MomentPageViewModel
{
    private readonly IMomentDiscoveryService _momentDiscoveryService;
    private ulong? _startupMomentId;
    private ulong _latestMomentId;
    private ulong _latestVideoMomentId;
    private ulong _latestNonVideoMomentId;
    private ulong _loadedVideoMomentId;
    private long _updatesAccountId;

    [ObservableProperty]
    public partial bool HasNewMoments { get; set; }

    [ObservableProperty]
    public partial List<IMomentSectionDetailViewModel> Sections { get; set; } = [];

    [ObservableProperty]
    public partial IMomentSectionDetailViewModel? SelectedSection { get; set; }

    [ObservableProperty]
    public partial bool IsCommentsOpened { get; set; }

    /// <summary>
    /// 区块初始化完成.
    /// </summary>
    public event EventHandler Initialized;

    /// <summary>
    /// 评论模块.
    /// </summary>
    public CommentMainViewModel CommentModule { get; }
}
