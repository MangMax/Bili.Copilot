// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Extensions;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 下载视图模型.
/// </summary>
public sealed partial class DownloadViewModel
{
    private const string VideoUserAgent = InternalHttpExtensions.VideoUserAgent;
    private readonly ILogger<DownloadViewModel> _logger;
    private readonly IBiliTokenResolver _tokenResolver;
    private readonly IBiliCookiesResolver _cookiesResolver;
    private readonly DownloadEngine _engine;
    private readonly DownloadPageViewModel _downloadPage;
    private string _currentTitle;
    internal string? VideoId { get; set; }
    internal string? PartId { get; set; }
    internal string? EpisodeId { get; set; }
    internal DownloadCollection? Collection { get; set; }
    internal string? DownloadGroupKey { get; set; }
    internal EntertainmentType? DownloadPgcType { get; set; }

    internal IReadOnlyDictionary<string, string>? EpisodeIds { get; set; }
    private Uri? _cover;
    private string? _author;
    private readonly string _ffmpegPath;
    private readonly string _downloadPath;
    private string _currentUrl;
    private string _parentUrl;
    private int _currentPartIndex;

    [ObservableProperty]
    public partial List<PlayerFormatInformation>? Formats { get; set; }

    [ObservableProperty]
    public partial List<VideoPart>? Parts { get; set; }

    [ObservableProperty]
    public partial List<EpisodeInformation>? Episodes { get; set; }

    /// <summary>
    /// 当前分P/剧集的 DASH 流信息，用于估算下载大小；未加载时为 <c>null</c>.
    /// </summary>
    public DashMediaInformation? PlaybackInfo { get; private set; }

    [ObservableProperty]
    public partial DownloadTaskViewModel? CurrentDownload { get; set; }

    internal Action<string>? NotifyQueued { get; set; }

    /// <summary>
    /// 元数据初始化完成事件.
    /// </summary>
    public event EventHandler MetaInitialized;

    /// <summary>
    /// 当前视频/剧集的总标题，分P选择对话框用它剥离分P标题里重复的系列名前缀.
    /// </summary>
    internal string CurrentTitle => _currentTitle;
}
