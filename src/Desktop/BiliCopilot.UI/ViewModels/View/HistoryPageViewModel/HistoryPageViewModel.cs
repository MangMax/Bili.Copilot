// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Search;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models;
using Richasy.WinUIKernel.Share.ViewModels;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 历史记录页面视图模型.
/// </summary>
public sealed partial class HistoryPageViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryPageViewModel"/> class.
    /// </summary>
    public HistoryPageViewModel(
        IViewHistoryService service,
        ISearchService searchService,
        ILogger<HistoryPageViewModel> logger)
    {
        _service = service;
        _searchService = searchService;
        _logger = logger;
    }

    [RelayCommand]
    private void Initialize()
    {
        if (IsSearchMode)
        {
            ExitSearch();
        }

        if (Sections.Count > 0)
        {
            return;
        }

        var types = Enum.GetValues<ViewHistoryTabType>().Where(p => p != ViewHistoryTabType.All).ToList();
        var sections = new List<IHistorySectionDetailViewModel>();
        foreach (var type in types)
        {
            var vm = type switch
            {
                ViewHistoryTabType.Video => (IHistorySectionDetailViewModel)new VideoHistorySectionDetailViewModel(_service),
                ViewHistoryTabType.Article => new ArticleHistorySectionDetailViewModel(_service),
                ViewHistoryTabType.Live => new LiveHistorySectionDetailViewModel(_service),
                _ => null,
            };

            if (vm is not null)
            {
                sections.Add(vm);
            }
        }

        Sections = sections;
        SelectSection(Sections.First());
        SectionInitialized?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Search(string? text)
    {
        var keyword = text?.Trim();
        if (string.IsNullOrEmpty(keyword))
        {
            ExitSearch();
            return;
        }

        if (IsSearching && string.Equals(SearchKeyword, keyword, StringComparison.Ordinal))
        {
            return;
        }

        ResetSearch(keyword);
        LoadMoreSearchResultCommand.Execute(default);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsSearchMode)
        {
            Search(SearchKeyword);
            return;
        }

        if (SelectedSection is { } section)
        {
            await section.RefreshCommand.ExecuteAsync(this);
        }
    }

    [RelayCommand]
    private async Task CleanAsync()
    {
        if (SelectedSection is not { } section)
        {
            return;
        }

        await _service.CleanHistoryAsync(section.Type);
        await Task.Delay(500);
        await section.RefreshCommand.ExecuteAsync(this);
    }

    [RelayCommand]
    private void SelectSection(IHistorySectionDetailViewModel section)
    {
        if (section is null || section == SelectedSection)
        {
            return;
        }

        SelectedSection = section;
        section.TryFirstLoadCommand.Execute(this);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadMoreSearchResultAsync()
    {
        if (IsSearching || _nextSearchPage is not int page)
        {
            return;
        }

        using var request = new CancellationTokenSource();
        _searchRequest = request;
        _nextSearchPage = null;
        var results = SearchVideos;
        IsSearching = true;
        IsSearchEmpty = false;
        try
        {
            var (videos, _, hasMore) = await _searchService.SearchHistoryVideosAsync(SearchKeyword, page, request.Token);
            if (_searchRequest != request || videos is not { Count: > 0 })
            {
                return;
            }

            foreach (var item in videos)
            {
                results.Add(new VideoItemViewModel(item, VideoCardStyle.History, RemoveSearchVideo));
            }

            if (_searchRequest == request)
            {
                _nextSearchPage = hasMore ? page + 1 : null;
                SearchUpdated?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (_searchRequest != request)
            {
                return;
            }

            _logger.LogError(ex, "搜索历史视频时失败");
            IsSearchFailed = true;
        }
        finally
        {
            if (_searchRequest == request)
            {
                _searchRequest = null;
                IsSearchEmpty = !IsSearchFailed && results.Count == 0;
                IsSearching = false;
            }
        }
    }

    [RelayCommand]
    private void ExitSearch() => ResetSearch(string.Empty);

    private void ResetSearch(string keyword)
    {
        var previous = _searchRequest;
        _searchRequest = null;
        _nextSearchPage = null;
        previous?.Cancel();

        IsSearchEmpty = false;
        IsSearchFailed = false;
        SearchKeyword = keyword;
        // 换绑新集合，避免在旧的 WinUI 列表仍在布局时清空它。
        SearchVideos = [];
        IsSearchMode = keyword.Length > 0;
        _nextSearchPage = IsSearchMode ? 0 : null;
        IsSearching = false;
    }

    private void RemoveSearchVideo(VideoItemViewModel item)
    {
        if (!SearchVideos.Remove(item))
        {
            return;
        }

        IsSearchEmpty = !IsSearching && !IsSearchFailed && SearchVideos.Count == 0;
        SearchUpdated?.Invoke(this, EventArgs.Empty);
    }
}
