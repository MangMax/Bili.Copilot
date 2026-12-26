// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Search;
using Richasy.BiliKernel.Bili.User;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 历史记录页面视图模型.
/// </summary>
public sealed partial class HistoryPageViewModel
{
    private readonly IViewHistoryService _service;
    private readonly ISearchService _searchService;
    private readonly ILogger<HistoryPageViewModel> _logger;
    private int? _nextSearchPage;
    private CancellationTokenSource? _searchRequest;

    [ObservableProperty]
    public partial IHistorySectionDetailViewModel? SelectedSection { get; set; }

    [ObservableProperty]
    public partial List<IHistorySectionDetailViewModel> Sections { get; set; } = [];

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial bool IsSearchMode { get; set; }

    [ObservableProperty]
    public partial string SearchKeyword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearchEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsSearchFailed { get; private set; }

    /// <summary>
    /// 初始化完成.
    /// </summary>
    public event EventHandler SectionInitialized;

    /// <summary>
    /// 搜索更新.
    /// </summary>
    public event EventHandler SearchUpdated;

    /// <summary>
    /// 搜索视频结果.
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<VideoItemViewModel> SearchVideos { get; private set; } = [];
}
