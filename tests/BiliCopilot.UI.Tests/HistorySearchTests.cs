// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.View;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Dispatching;
using Richasy.BiliKernel.Bili.Search;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.BiliKernel.Models.Media;
using Richasy.BiliKernel.Models.Search;
using Richasy.BiliKernel.Models.User;

namespace BiliCopilot.UI.Tests;

public sealed class HistorySearchTests : IDisposable
{
    private readonly DispatcherQueue _dispatcher = new();
    private readonly SearchService _service = new();
    private readonly HistoryPageViewModel _page;

    public HistorySearchTests()
    {
        NavigationTestServices.Current.Value = new() { [typeof(DispatcherQueue)] = _dispatcher };
        _page = new(null!, _service, NullLogger<HistoryPageViewModel>.Instance);
    }

    public void Dispose() => NavigationTestServices.Current.Value = null;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewKeywordStartsImmediatelyAndKeepsItsLoadingStateWhenOldResponseArrives(bool canceled)
    {
        var first = Search("A");
        var a = Assert.Single(_service.Requests);
        var second = Search("B");
        Assert.True(a.Token.IsCancellationRequested);
        if (canceled)
        {
            a.Completion.SetCanceled();
        }
        else
        {
            a.Complete("A");
        }

        await first;
        Assert.Equal(["A", "B"], _service.Requests.Select(r => r.Keyword));
        Assert.True(_page.IsSearching);
        Assert.False(_page.IsSearchEmpty);
        Assert.Empty(_page.SearchVideos);

        _service.Requests[1].Complete("B");
        await second;
        Assert.Equal("B", Assert.Single(_page.SearchVideos).Data.Identifier.Id);
        Assert.False(_page.IsSearching);
    }

    [Fact]
    public async Task ImmediateResultsSurvivePendingDispatcherCallbacks()
    {
        _service.Immediate = true;
        await Search("B");
        _dispatcher.Drain();

        Assert.Equal("B", Assert.Single(_page.SearchVideos).Data.Identifier.Id);
        Assert.False(_page.IsSearchEmpty);
        Assert.False(_page.IsSearching);
    }

    [Fact]
    public async Task SingleRequestShowsTheMatchingHistoryVideo()
    {
        var task = Search("A");
        _dispatcher.Drain();
        Assert.Single(_service.Requests).Complete("A");
        await task;

        Assert.Equal("A", Assert.Single(_page.SearchVideos).Data.Identifier.Id);
        Assert.Equal("A", _page.SearchKeyword);
        Assert.False(_page.IsSearchEmpty);
    }

    [Fact]
    public async Task SameKeywordAndRepeatedLoadCoalesceWhileSearching()
    {
        var task = Search("A");
        _page.SearchCommand.Execute("A");
        await _page.LoadMoreSearchResultCommand.ExecuteAsync(null);
        var request = Assert.Single(_service.Requests);
        Assert.False(request.Token.IsCancellationRequested);
        request.Complete("A");
        await task;
        Assert.Equal("A", Assert.Single(_page.SearchVideos).Data.Identifier.Id);
    }

    [Fact]
    public async Task PreviousPageCannotAppendOrEndPaginationForTheNextKeyword()
    {
        var first = Search("A");
        _service.Requests[0].Complete("A0", hasMore: true);
        await first;
        var oldPage = _page.LoadMoreSearchResultCommand.ExecuteAsync(null);
        var current = Search("B");
        Assert.Empty(_page.SearchVideos);
        _service.Requests[2].Complete("B0", hasMore: true);
        await current;

        _service.Requests[1].Complete("A1");
        await oldPage;
        var next = _page.LoadMoreSearchResultCommand.ExecuteAsync(null);
        Assert.Equal([("A", 0), ("A", 1), ("B", 0), ("B", 1)], _service.Requests.Select(r => (r.Keyword, r.Page)));
        _service.Requests[3].Complete("B1");
        await next;
        await _page.LoadMoreSearchResultCommand.ExecuteAsync(null);
        Assert.Equal(4, _service.Requests.Count);
        Assert.Equal(["B0", "B1"], _page.SearchVideos.Select(item => item.Data.Identifier.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExitInvalidatesPendingSuccessAndFailure(bool failed)
    {
        var task = Search("A");
        var request = Assert.Single(_service.Requests);
        _page.ExitSearchCommand.Execute(null);
        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(_page.IsSearching);
        if (failed)
        {
            request.Completion.SetException(new InvalidOperationException());
        }
        else
        {
            request.Complete("A", hasMore: true);
        }

        await task;
        await _page.LoadMoreSearchResultCommand.ExecuteAsync(null);
        Assert.Single(_service.Requests);
        Assert.False(_page.IsSearchMode);
        Assert.False(_page.IsSearchFailed);
        Assert.False(_page.IsSearchEmpty);
        Assert.Empty(_page.SearchKeyword);
        Assert.Empty(_page.SearchVideos);
    }

    [Fact]
    public async Task FailureCanRefreshAndOnlySuccessfulEmptyResultsShowEmptyState()
    {
        var task = Search("A");
        _service.Requests[0].Completion.SetException(new InvalidOperationException());
        await task;
        Assert.True(_page.IsSearchFailed);
        Assert.False(_page.IsSearchEmpty);
        Assert.False(_page.IsSearching);

        await _page.RefreshCommand.ExecuteAsync(null);
        Assert.True(_page.IsSearching);
        Assert.False(_page.IsSearchFailed);
        Assert.False(_page.IsSearchEmpty);
        _service.Requests[1].Completion.SetResult(([], 0, false));
        await _page.LoadMoreSearchResultCommand.ExecutionTask!;
        Assert.True(_page.IsSearchEmpty);
        Assert.False(_page.IsSearchFailed);
        Assert.False(_page.IsSearching);
    }

    private Task Search(string keyword)
    {
        _page.SearchCommand.Execute(keyword);
        return _page.LoadMoreSearchResultCommand.ExecutionTask!;
    }

    private sealed record Request(string Keyword, int Page, CancellationToken Token)
    {
        public TaskCompletionSource<(IReadOnlyList<VideoInformation>?, int, bool)> Completion { get; }
            = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(string id, bool hasMore = false)
        {
            var video = new VideoInformation(
                new MediaIdentifier(id, id, new BiliImage(new Uri($"https://example.invalid/{id}.png"))),
                new PublisherProfile(new UserProfile("42")));
            Completion.SetResult(([video], 1, hasMore));
        }
    }

    private sealed class SearchService : ISearchService
    {
        public bool Immediate { get; set; }
        public List<Request> Requests { get; } = [];

        public Task<(IReadOnlyList<VideoInformation>?, int, bool)> SearchHistoryVideosAsync(string keyword, int pageNumber, CancellationToken cancellationToken)
        {
            var request = new Request(keyword, pageNumber, cancellationToken);
            Requests.Add(request);
            if (Immediate)
            {
                request.Complete(keyword);
            }

            return request.Completion.Task;
        }

        public Task<IReadOnlyList<HotSearchItem>> GetTotalHotSearchAsync(int count, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<SearchRecommendItem>> GetSearchRecommendsAsync(CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<SearchSuggestItem>> GetSearchSuggestsAsync(string keyword, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<(IReadOnlyList<VideoInformation>, int?)> GetComprehensiveSearchResultAsync(string keyword, int? page, ComprehensiveSearchSortType sort, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<(IReadOnlyList<SearchResultItem>, string?)> GetPartitionSearchResultAsync(string keyword, SearchPartition partition, string? offset, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public Task<(IReadOnlyList<VideoInformation>?, int, bool)> SearchUserVideosAsync(string userId, string keyword, int pageNumber, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
