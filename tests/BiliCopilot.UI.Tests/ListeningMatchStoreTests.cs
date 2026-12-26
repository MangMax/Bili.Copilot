// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.IO;
using System.Threading;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningMatchStoreTests
{
    private static readonly ListeningTrack Song = new("Blue", "Ocean", "Waves", 150,
        [new(0, 2, "Hello", [new(0, 2, "Hello")])]);

    [Fact]
    public async Task RestoreAcrossSessionsIsolatesPartsAndRespectsClear()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ListeningMatchStore(folder.FullName);
            await store.SaveAsync("video:10:20", new(Song, -1.5));
            var reopened = new ListeningMatchStore(folder.FullName);
            var restored = await reopened.ReadAsync("video:10:20", CancellationToken.None);
            Assert.Equal(-1.5, restored!.Offset);
            Assert.Equal("Hello", restored.Track!.Lines[0].Words[0].Text);
            Assert.Null(await reopened.ReadAsync("video:10:21", CancellationToken.None));
            await reopened.SaveAsync("video:10:20", new(null, 0));
            Assert.Equal(new ListeningMatch(null, 0), await store.ReadAsync("video:10:20", CancellationToken.None));
            await File.WriteAllTextAsync(Directory.GetFiles(folder.FullName).Single(), "{", CancellationToken.None);
            Assert.Null(await reopened.ReadAsync("video:10:20", CancellationToken.None));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void LineOnlyLyricsAllowEmptyWordsButRejectMissingWordData()
    {
        Assert.True(ListeningMatchStore.ValidTrack(Song with { Lines = [new(0, 2, "Hello", [])] }));
        Assert.False(ListeningMatchStore.ValidTrack(Song with { Lines = [new(0, 2, "Hello", null!)] }));
        Assert.False(ListeningMatchStore.ValidTrack(Song with { Lines = [new(0, 2, "Hello", [null!])] }));
    }

    [Theory]
    [InlineData("Blue Ocean", 153, true)]
    [InlineData("ocean blue", 149, true)]
    [InlineData("Blue", 145, false)]
    [InlineData("Blue Cover", 150, false)]
    [InlineData("Blue", 0, false)]
    public void RequireMatchingTitleAndDuration(string query, double duration, bool expected)
    {
        Assert.Equal(expected, ListeningMatchStore.SelectExact([Song], query, duration) is not null);
        Assert.Equal(expected, ListeningMatchStore.SelectExact([Song, Song], query, duration) is not null);
    }

    [Fact]
    public void RuleSupersedesAutomaticMatchesButRespectsExplicitChoices()
    {
        var saved = new ListeningMatch(Song, 0);
        Assert.True(saved.CanReuse("new", "Blue"));
        Assert.True((saved with { Origin = ListeningOrigin.File }).CanReuse("new", "Blue"));
        Assert.False((saved with { Origin = ListeningOrigin.AI }).CanReuse("new", "Blue"));
        var rule = saved with { Origin = ListeningOrigin.Rule, AppliedRule = "old" };
        Assert.True(rule.CanReuse("old", "Blue"));
        Assert.False(rule.CanReuse("new", "Blue"));
        Assert.False(rule.CanReuse("", null));
        var cleared = new ListeningMatch(null, 0) { AppliedRule = "old" };
        Assert.True(cleared.CanReuse("old", "Blue"));
        Assert.False(cleared.CanReuse("new", "Blue"));
    }

    [Fact]
    public async Task ReopenPartialAlbumKeepsTheSelectedLyricsAndOffsetAcrossAnUnmatchedSong()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            const string key = "video:10:20";
            var match = new ListeningMatch(null, 0)
            {
                Origin = ListeningOrigin.AI,
                AppliedRule = "title",
                Program = new([
                    new("Blue", 0, 150, Song, 1.5, ListeningOrigin.Manual),
                    new("Unknown", 150, 320, null),
                    new("Waves", 320, 470, Song with { Title = "Waves" }),
                ], false),
            };
            await new ListeningMatchStore(folder.FullName).SaveAsync(key, match);
            var saved = await new ListeningMatchStore(folder.FullName).ReadAsync(key, CancellationToken.None);
            Assert.True(saved!.CanReuse("title", "Album"));
            Assert.False(saved.CanReuse("changed", "Album"));
            var album = Assert.IsType<ListeningProgram>(saved.Program);
            Assert.Null(album.Songs[album.IndexAt(190)].Track);
            Assert.Equal("Waves", album.Songs[album.IndexAt(350)].Track!.Title);
            var selected = album.Songs[album.IndexAt(10)];
            Assert.Equal("Blue", selected.Track!.Title);
            Assert.Equal(1.5, selected.Offset);
            Assert.Equal(ListeningOrigin.Manual, selected.Origin);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void PreferNearestVersionOfSameSong()
    {
        var near = Song with { LibraryId = 1 };
        var far = Song with { LibraryId = 2, Duration = 152.5 };
        Assert.Same(near, ListeningMatchStore.SelectExact([far, near], "Ocean Blue", 150));
        Assert.Same(near, ListeningMatchStore.SelectExact([near, far], "Blue", 150));
        Assert.Same(near, ListeningMatchStore.SelectExact([near, far], "Blue", 151));
        Assert.Same(near, ListeningMatchStore.SelectExact([near], "Blue Ocean", 155));
        Assert.Null(ListeningMatchStore.SelectExact([near], "Blue", 155));
    }

    [Fact]
    public async Task PersistSourceRuleAndLibraryVersion()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ListeningMatchStore(folder.FullName);
            var match = new ListeningMatch(Song with { LibraryId = 42 }, 0.3) { Origin = ListeningOrigin.Rule, AppliedRule = "(.+)" };
            await store.SaveAsync("video:3:1", match);
            var loaded = await store.ReadAsync("video:3:1", CancellationToken.None);
            Assert.Equal(ListeningOrigin.Rule, loaded!.Origin);
            Assert.Equal("(.+)", loaded.AppliedRule);
            Assert.Equal(42L, loaded.Track!.LibraryId);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void SameSongAcrossAlbumsAutomaticallyChoosesSynchronizedVersion()
    {
        var query = ListeningSongRule.TryExtract(@"^\d+\.\s*(?<title>[^-]+)-(?<artist>.+)$", "013. 菊花台-周杰伦");
        Assert.Equal("菊花台 周杰伦", query);
        var original = Song with { Title = "菊花台", Artist = "周杰伦", Duration = 294, Album = "依然范特西", LibraryId = 18466 };
        var single = original with { Album = "菊花台", LibraryId = 7975628 };
        var other = original with { Album = "Still Fantasy", LibraryId = 5708418 };
        var extra = original with { Title = "菊花台 - 周杰伦", LibraryId = 38357539 };
        var candidates = new[] { single, extra, original, other };
        Assert.Same(original, ListeningMatchStore.SelectExact(candidates, query!, 294));
        Assert.Same(original, ListeningMatchStore.SelectExact(candidates.Reverse(), query!, 294));
        var lineOnly = original with { Lines = [new(0, 2, "Hello", [])] };
        Assert.Same(single, ListeningMatchStore.SelectExact([lineOnly, single], query!, 294));
    }

    [Fact]
    public void TiedArtistsNeedAnExplicitChoiceForTitleOnly()
    {
        var cover = Song with { Artist = "Other" };
        Assert.Null(ListeningMatchStore.SelectExact([Song, cover], "Blue", 150));
        Assert.Same(Song, ListeningMatchStore.SelectExact([Song, cover], "Blue Ocean", 150));
        Assert.Null(ListeningMatchStore.SelectExact([Song, cover], "Blue Ocean", 170));
    }
}
