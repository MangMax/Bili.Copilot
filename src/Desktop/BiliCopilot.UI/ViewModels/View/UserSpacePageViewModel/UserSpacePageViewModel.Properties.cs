// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Search;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models.User;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 用户动态页视图模型.
/// </summary>
public sealed partial class UserSpacePageViewModel
{
    private readonly IRelationshipService _relationshipService;
    private readonly IUserService _userService;
    private readonly ISearchService _searchService;
    private readonly ILogger<UserSpacePageViewModel> _logger;
    private UserProfile _profile;
    private int _searchPn;
    private bool _preventLoadMoreSearch;

    /// <summary>
    /// 目标加载代次，每次收到新的用户参数递增.
    /// </summary>
    /// <remarks>
    /// 用户空间页是参数化页面，视图模型为单例。旧目标的迟到响应不得写入
    /// 关注态、用户卡片或搜索状态。
    /// </remarks>
    private int _loadGeneration;

    private readonly object _loadLock = new();

    private CancellationTokenSource? _loadCancellation;

    /// <summary>
    /// 搜索加载代次，每次发起搜索或退出搜索递增.
    /// </summary>
    private int _searchGeneration;

    private readonly object _searchLock = new();

    private CancellationTokenSource? _searchCancellation;

    /// <summary>
    /// 顶部分区：主页、动态、投稿.
    /// </summary>
    [ObservableProperty]
    public partial List<UserSpaceTabViewModel> Tabs { get; set; } = [];

    /// <summary>
    /// 当前分区.
    /// </summary>
    [ObservableProperty]
    public partial UserSpaceTabViewModel? SelectedTab { get; set; }

    /// <summary>
    /// 当前是否主页分区.
    /// </summary>
    [ObservableProperty]
    public partial bool IsHomeTab { get; set; }

    /// <summary>
    /// 当前是否动态分区.
    /// </summary>
    [ObservableProperty]
    public partial bool IsMomentsTab { get; set; }

    /// <summary>
    /// 当前是否投稿分区.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSubmissionTab { get; set; }

    /// <summary>
    /// 动态分区使用的视图模型.
    /// </summary>
    [ObservableProperty]
    public partial UserMomentDetailViewModel? MomentSection { get; set; }

    /// <summary>
    /// 动态分区的筛选：全部 / 视频.
    /// </summary>
    [ObservableProperty]
    public partial List<UserSpaceTabViewModel> MomentFilterTabs { get; set; } = [];

    /// <summary>
    /// 当前动态筛选.
    /// </summary>
    [ObservableProperty]
    public partial UserSpaceTabViewModel? SelectedMomentFilter { get; set; }

    /// <summary>
    /// 当前是否展示全部动态.
    /// </summary>
    [ObservableProperty]
    public partial bool IsAllMomentFilter { get; set; } = true;

    /// <summary>
    /// 当前是否展示视频（视频投稿列表）.
    /// </summary>
    [ObservableProperty]
    public partial bool IsVideoMomentFilter { get; set; }

    /// <summary>
    /// 主页的最近投稿：首页到达时取一份快照，之后翻页不再改动.
    /// </summary>
    public ObservableCollection<VideoItemViewModel> HomeVideos { get; } = new();

    /// <summary>
    /// 主页的最近动态：随动态分区增量追加，到达上限后不再增长.
    /// </summary>
    public ObservableCollection<MomentItemViewModel> HomeMoments { get; } = new();

    /// <summary>
    /// 投稿分区：视频、专栏、动态.
    /// </summary>
    [ObservableProperty]
    public partial List<UserSpaceTabViewModel> SubmissionTabs { get; set; } = [];

    /// <summary>
    /// 当前投稿分区.
    /// </summary>
    [ObservableProperty]
    public partial UserSpaceTabViewModel? SelectedSubmissionTab { get; set; }

    /// <summary>
    /// 投稿视频（分页）.
    /// </summary>
    public UserSpaceVideoFeedViewModel VideoFeed { get; }

    /// <summary>
    /// 投稿专栏（分页）.
    /// </summary>
    public UserSpaceArticleFeedViewModel ArticleFeed { get; }

    /// <summary>
    /// 投稿音频（分页）.
    /// </summary>
    public UserSpaceAudioFeedViewModel AudioFeed { get; }

    /// <summary>
    /// 用户合集（分页）.
    /// </summary>
    public UserSpaceCollectionFeedViewModel CollectionFeed { get; }

    /// <summary>
    /// 投稿动态（图文）：从动态分区增量过滤，不整份重建.
    /// </summary>
    public ObservableCollection<MomentItemViewModel> SubmissionMoments { get; } = new();

    /// <summary>
    /// 投稿动态是否为空；只在一次加载结束后更新，避免首屏加载时先闪一下空状态.
    /// </summary>
    [ObservableProperty]
    public partial bool IsSubmissionMomentsEmpty { get; set; }

    /// <summary>
    /// 当前展示投稿视频.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSubmissionVideos { get; set; } = true;

    /// <summary>
    /// 当前展示投稿专栏.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSubmissionArticles { get; set; }

    /// <summary>
    /// 当前展示投稿动态.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSubmissionMoments { get; set; }

    /// <summary>
    /// 当前展示投稿音频.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSubmissionAudio { get; set; }

    /// <summary>
    /// 当前展示合集.
    /// </summary>
    [ObservableProperty]
    public partial bool ShowSubmissionCollections { get; set; }

    [ObservableProperty]
    public partial List<UserMomentDetailViewModel> Sections { get; set; } = [];

    [ObservableProperty]
    public partial UserMomentDetailViewModel? SelectedSection { get; set; }

    [ObservableProperty]
    public partial bool IsCommentsOpened { get; set; }

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsFollowed { get; set; }

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial bool IsSearchMode { get; set; }

    [ObservableProperty]
    public partial string SearchKeyword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearchEmpty { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvatarVip))]
    public partial UserCard? Card { get; set; }

    /// <summary>
    /// 页头头像地址.
    /// </summary>
    /// <remarks>
    /// 页面生命周期内始终优先使用导航参数里的头像：它就是用户点击的那张图，
    /// 与卡片共用同一份 CDN 地址与磁盘缓存，既能让页头立即显示、避免闪变，
    /// 也能让串联动画的目标保持稳定。卡片数据仍提供其余资料字段.
    /// </remarks>
    [ObservableProperty]
    public partial Uri? AvatarUri { get; private set; }

    partial void OnCardChanged(UserCard? value)
    {
        // WinRT 会将同值 URI 重新封送成新对象，重复赋值会令图片控件清空并重载。
        // 只有导航未带图且卡片属于当前用户时，才需要用卡片补图。
        if (_profile?.Avatar?.Uri is null)
        {
            var user = value?.Profile?.User;
            AvatarUri = user?.Id == _profile?.Id ? user?.Avatar?.Uri : null;
        }
    }

    private bool? _originVip;

    public bool IsAvatarVip => Card?.Profile?.IsVip ?? _originVip ?? false;

    [ObservableProperty]
    public partial bool IsUserInformationLoading { get; set; }

    [ObservableProperty]
    public partial bool HasUserInformationError { get; set; }

    /// <summary>
    /// 区块初始化完成.
    /// </summary>
    public event EventHandler Initialized;

    /// <summary>
    /// 搜索更新.
    /// </summary>
    public event EventHandler SearchUpdated;

    /// <summary>
    /// 评论模块.
    /// </summary>
    public CommentMainViewModel CommentModule { get; }

    /// <summary>
    /// 搜索视频结果.
    /// </summary>
    public ObservableCollection<VideoItemViewModel> SearchVideos { get; } = new();

    /// <summary>
    /// 当前目标加载代次；页面卸载时用它只取消本页面发起的那一代加载.
    /// </summary>
    public int CurrentLoadGeneration
    {
        get
        {
            lock (_loadLock)
            {
                return _loadGeneration;
            }
        }
    }

    private CancellationToken CurrentLoadToken
    {
        get
        {
            lock (_loadLock)
            {
                if (_loadCancellation is null)
                {
                    return CancellationToken.None;
                }

                try
                {
                    return _loadCancellation.Token;
                }
                catch (ObjectDisposedException)
                {
                    return CancellationToken.None;
                }
            }
        }
    }
}
