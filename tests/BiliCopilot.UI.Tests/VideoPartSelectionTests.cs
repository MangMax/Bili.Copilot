// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Tests;

public sealed class VideoPartSelectionTests
{
    private static readonly VideoPart[] Parts = [Part("c1", 1), Part("c2", 2), Part("c3", 3)];

    private static VideoPart Part(string cid, int index)
        => new(new MediaIdentifier(cid, null, null), index, 100);

    [Theory]
    [InlineData("c1", 61, null, 61)]
    [InlineData("c2", 61, null, 0)]
    [InlineData("c2", 163, null, 0)]
    [InlineData("c1", 98, null, 0)]
    [InlineData("c1", 61, 0d, 0)]
    [InlineData("c2", 61, 30d, 30)]
    public void ResumeHonorsPartIdentityDurationAndExplicitSeek(string cid, double seconds, double? requested, double expected)
    {
        var history = new PlayerProgress(seconds, PlayerProgressStatus.Playing, cid);
        Assert.Equal(expected, VideoPartSelection.StartPosition(Parts[0], history, requested, videoDuration: 400));
    }

    [Fact]
    public void NothingPreferredPicksTheFirstPart()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, null, null, null);
        Assert.Equal("c1", part?.Identifier.Id);
    }

    [Fact]
    public void ExplicitPartIdWinsOverEverything()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, "c3", preferredPartNumber: 2, historyPartId: "c1");
        Assert.Equal("c3", part?.Identifier.Id);
    }

    [Fact]
    public void PageNumberPicksByPlaybackOrder()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, null, preferredPartNumber: 2, null);
        Assert.Equal("c2", part?.Identifier.Id);
    }

    [Fact]
    public void PageNumberUsesPlaybackOrderNotTheReportedIndex()
    {
        // The server can order parts differently from the page numbers it reports.
        var shuffled = new[] { Part("c3", 3), Part("c1", 1), Part("c2", 2) };
        var part = VideoPartSelection.SelectInitialPart(shuffled, null, preferredPartNumber: 2, null);
        Assert.Equal("c1", part?.Identifier.Id); // Position 2 in playback order.
    }

    [Fact]
    public void OutOfRangePageNumberFallsBackToTheReportedIndex()
    {
        // p=4 with only 2 parts is meaningless as a position, but a part may still report it.
        var sparse = new[] { Part("c1", 1), Part("c4", 4) };
        var part = VideoPartSelection.SelectInitialPart(sparse, null, preferredPartNumber: 4, null);
        Assert.Equal("c4", part?.Identifier.Id);
    }

    [Fact]
    public void HistoryIsUsedWhenNothingIsPreferred()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, null, null, historyPartId: "c2");
        Assert.Equal("c2", part?.Identifier.Id);
    }

    [Fact]
    public void PreferredNumberWinsOverHistory()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, null, preferredPartNumber: 3, historyPartId: "c2");
        Assert.Equal("c3", part?.Identifier.Id);
    }

    [Fact]
    public void UnknownPreferencesFallBackToTheFirstPart()
    {
        var part = VideoPartSelection.SelectInitialPart(Parts, "missing", preferredPartNumber: 99, historyPartId: "missing");
        Assert.Equal("c1", part?.Identifier.Id);
    }

    [Fact]
    public void SinglePartIsAlwaysIt()
    {
        var single = new[] { Part("only", 1) };
        Assert.Equal("only", VideoPartSelection.SelectInitialPart(single, null, 5, null)?.Identifier.Id);
    }

    [Fact]
    public void NoPartsMeansNothingToPlay()
    {
        Assert.Null(VideoPartSelection.SelectInitialPart(null, "c1", 1, "c1"));
        Assert.Null(VideoPartSelection.SelectInitialPart(Array.Empty<VideoPart>(), null, null, null));
    }
}
