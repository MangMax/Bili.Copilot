// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Tests;

public sealed class PlaybackOrderTests
{
    private readonly PlaybackOrder _order = new();
    private static readonly string[] Ids = ["c1", "c2", "c3", "c4"];

    [Theory]
    [InlineData(PlaybackOrder.Sequential, "c1", -1, null)]
    [InlineData(PlaybackOrder.Sequential, "c2", 1, "c3")]
    [InlineData(PlaybackOrder.Sequential, "c4", 1, null)]
    [InlineData(PlaybackOrder.RepeatAll, "c1", -1, "c4")]
    [InlineData(PlaybackOrder.RepeatAll, "c4", 1, "c1")]
    [InlineData(PlaybackOrder.RepeatAll, "c3", -1, "c2")]
    [InlineData(PlaybackOrder.RepeatAll, "missing", 1, null)]
    [InlineData(PlaybackOrder.Shuffle, "missing", 1, null)]
    public void AdjacentHonorsQueueBoundaries(int mode, string current, int offset, string? expected)
        => Assert.Equal(expected, _order.Adjacent(Ids, id => id, current, offset, mode));

    [Fact]
    public void ShufflePreviewsAreStableAcrossReloadsAndPreviousRetracesTheSameRound()
    {
        var seen = new List<string> { "c3" };
        Assert.Null(Part(seen[0], -1));
        while (seen.Count < Ids.Length)
        {
            var current = seen[^1];
            var preview = Assert.IsType<VideoPart>(Part(current, 1));
            var next = Assert.IsType<VideoPart>(Part(current, 1));
            Assert.NotSame(preview, next);
            Assert.Equal(preview.Identifier.Id, next.Identifier.Id);
            Assert.DoesNotContain(next.Identifier.Id, seen);
            seen.Add(next.Identifier.Id);
            Assert.Equal(current, Part(seen[^1], -1)?.Identifier.Id);
        }

        Assert.Null(Part(seen[^1], 1));
        Assert.Equal(Ids, seen.Order());
    }

    [Fact]
    public void ResettingShuffleStartsWithCurrentAndReplacesStaleKeys()
    {
        var next = Assert.IsType<VideoPart>(Part("c2", 1));
        _order.Reset();
        Assert.Null(Part(next.Identifier.Id, -1));
        string[] replaced = ["c2", "other"];
        Assert.Equal("other", _order.Adjacent(replaced, id => id, "c2", 1, PlaybackOrder.Shuffle));
        Assert.Null(_order.Adjacent(replaced, id => id, "c2", -1, PlaybackOrder.Shuffle));
    }

    [Fact]
    public void EmptyAndSingleItemQueuesNeverIndexOutsideTheList()
    {
        Assert.Null(_order.Adjacent(Array.Empty<string>(), id => id, "only", 1, PlaybackOrder.RepeatAll));
        string[] single = ["only"];
        Assert.Null(_order.Adjacent(single, id => id, "only", 1, PlaybackOrder.Shuffle));
        Assert.Equal("only", _order.Adjacent(single, id => id, "only", 1, PlaybackOrder.RepeatAll));
    }

    private VideoPart? Part(string current, int offset)
    {
        var parts = Ids.Select((id, index) => new VideoPart(new MediaIdentifier(id, "同名", null), index + 1, 100)).ToArray();
        return _order.Adjacent(parts, part => part.Identifier.Id, current, offset, PlaybackOrder.Shuffle);
    }
}
