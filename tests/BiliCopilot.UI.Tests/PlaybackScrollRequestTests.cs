// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class PlaybackScrollRequestTests
{
    [Fact]
    public void LongListUsesTheCurrentDisplayOrderAcrossSortAndRemount()
    {
        var episodes = Enumerable.Range(1, 1200).ToArray();
        var request = new PlaybackScrollRequest<int>(episode => episode == 1189);

        request.Request();
        Assert.Equal(1188, request.TakeIndex(episodes, hasViewport: true));

        request.Request();
        Assert.Equal(11, request.TakeIndex(episodes.Reverse().ToArray(), hasViewport: true));

        request.Request();
        Assert.Equal(0, request.TakeIndex([1189, 1200, 1], hasViewport: true));
    }

    [Fact]
    public void LateDataAndLayoutConsumeOnlyOneRequestForTheLatestSelection()
    {
        var selected = 1;
        var request = new PlaybackScrollRequest<int>(part => part == selected);
        request.Request();
        Assert.Equal(-1, request.TakeIndex(null, hasViewport: true));
        Assert.Equal(-1, request.TakeIndex([], hasViewport: true));
        Assert.Equal(-1, request.TakeIndex([1, 2, 3], hasViewport: false));

        selected = 3;
        Assert.Equal(2, request.TakeIndex([1, 2, 3], hasViewport: true));
        Assert.False(request.IsPending);
        Assert.Equal(-1, request.TakeIndex([1, 2, 3], hasViewport: true));
    }

    [Fact]
    public void GroupWithoutCurrentEpisodeDoesNotScrollOrKeepRetrying()
    {
        var request = new PlaybackScrollRequest<int>(episode => episode == 2);
        request.Request();
        Assert.Equal(-1, request.TakeIndex([101, 102], hasViewport: true));
        Assert.False(request.IsPending);

        request.Request();
        Assert.Equal(1, request.TakeIndex([1, 2], hasViewport: true));
    }

    [Fact]
    public void UnloadCancelsQueuedWorkBeforeReopeningTheSection()
    {
        var request = new PlaybackScrollRequest<int>(episode => episode == 5);
        request.Request();
        request.Cancel();
        Assert.Equal(-1, request.TakeIndex([4, 5], hasViewport: true));

        request.Request();
        request.Request();
        Assert.Equal(1, request.TakeIndex([4, 5], hasViewport: true));
        Assert.Equal(-1, request.TakeIndex([4, 5], hasViewport: true));
    }
}
