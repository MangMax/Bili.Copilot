// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningMediaTests
{
    private static readonly ListeningTrack Track = new("Through the Night", "IU", "Palette", 255, []);

    [Fact]
    public void MatchedSongPublishesItsOwnClockAndTags()
    {
        var segment = new ListeningSegment("query", 190, 439, Track, Offset: 2.5);
        var media = ListeningMedia.Create(Track, segment, null, "Part 1", "Compilation", "Channel", 6100);
        Assert.Equal(new ListeningMedia("Through the Night", "IU", "Palette", 190, 249), media);
        Assert.Equal(50, media.Position(240));
        Assert.Equal(240, media.Seek(50));
        Assert.Equal(0, media.Position(180));
        Assert.Equal(249, media.Position(500));
        Assert.Equal(190, media.Seek(-5));
        Assert.InRange(media.Seek(250), 438.98, 438.999);
    }

    [Fact]
    public void MovingToUnmatchedChapterDoesNotCarryOverAlbumOrSong()
    {
        var segment = new ListeningSegment("Next song", 439, 680, null);
        var media = ListeningMedia.Create(null, segment, "Old query", null, "Compilation", "Channel", 6100);
        Assert.Equal(new ListeningMedia("Next song", "Channel", "", 439, 241), media);
        Assert.Equal(0, media.Position(439));
    }

    [Fact]
    public void StandaloneSongUsesPlaybackDurationBeforeLibraryDuration()
    {
        var media = ListeningMedia.Create(Track, null, null, null, "Video", "Channel", 249);
        Assert.Equal(249, media.Duration);
        Assert.Equal(50, media.Position(50));
        Assert.Equal(50, media.Seek(50));
        Assert.Equal(255, ListeningMedia.Create(Track, null, null, null, null, null, 0).Duration);
    }

    [Theory]
    [InlineData("Song", "P1", "Song")]
    [InlineData(null, "P1", "P1")]
    [InlineData(" ", null, "Video")]
    public void UnknownSongsUseTheBestAvailableTitle(string? query, string? part, string expected)
    {
        var media = ListeningMedia.Create(null, null, query, part, "Video", "Channel", 0);
        Assert.Equal(expected, media.Title);
        Assert.Equal(0, media.Seek(30));
    }
}
