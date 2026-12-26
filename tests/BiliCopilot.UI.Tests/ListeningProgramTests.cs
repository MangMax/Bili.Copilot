// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningProgramTests
{
    private static ListeningTrack Track(string title, double duration) =>
        new(title, "IU", "Album", duration, [new(4, 10, "first line", []), new(12, 16, "next line", []), new(20, 24, "last line", [])]);

    private static Task<(ListeningSegment[] Songs, bool Estimated, IReadOnlyList<ListeningTrack> Candidates)> Match(
        ListeningRecognition recognition, string plan, string ranking, params ListeningTrack[] library)
    {
        var first = true;
        return recognition.MatchAsync((prompt, _) =>
        {
            var answer = first ? plan : ranking;
            first = false;
            return Task.FromResult(answer);
        }, (query, duration, token) => Task.FromResult<IReadOnlyList<ListeningTrack>>(
            library.Where(t => query.Contains(t.Title, StringComparison.OrdinalIgnoreCase)).ToArray()),
            (_, _) => { }, CancellationToken.None);
    }

    [Fact]
    public async Task CandidateChoiceAllowsSixSecondsWithoutShiftingTheIntro()
    {
        var result = await Match(new("现场", 249, [], []), """[{"query":"Blue"}]""", "[[0,1]]",
            Track("Blue", 248), Track("Blue", 255));
        var song = Assert.Single(result.Songs);
        Assert.Equal(255, song.Track!.Duration);
        Assert.Equal(0, song.Offset);
        Assert.Equal(249, song.End);
    }

    [Fact]
    public async Task MatchingCaptionAnchorsCalibratePerSongInsteadOfUsingDurationDifference()
    {
        var captions = Track("Blue", 255).Lines.Select(l => l with { Start = l.Start + 202.5, End = l.End + 202.5 }).ToArray();
        var result = await Match(new("IU", 449, [new("A", 0), new("B", 200)], captions),
            """[{"query":"One","start":1},{"query":"Blue","start":221}]""", "[[0,0],[1,0]]",
            Track("One", 200), Track("Blue", 255));
        Assert.False(result.Estimated);
        Assert.Equal(200, result.Songs[1].Start);
        Assert.Equal(-2.5, result.Songs[1].Offset);
        Assert.Equal(0, result.Songs[0].Offset);
    }

    [Fact]
    public async Task DescriptionCuesRespectHoursAndDoNotLeakLyricsAcrossAnUnmatchedSong()
    {
        var cues = ListeningRecognition.ReadTimestamps("P1【00:01】BBIBBI P2【03:13】夜信 P3【07:28】Autumn Morning", 650);
        Assert.Equal([1d, 193d, 448d], cues.Select(c => c.Start));
        Assert.Equal(3641, ListeningRecognition.ReadTimestamps("00:00 A 01:00:41 B", 3920)[1].Start);
        var result = await Match(new("IU", 650, cues, []),
            """[{"query":"BBIBBI IU"},{"query":"夜信 IU"},{"query":"Autumn Morning IU"}]""",
            "[[0,0],[2,0]]", Track("BBIBBI", 192), Track("Autumn Morning", 200));
        var album = new ListeningProgram(result.Songs, result.Estimated);
        Assert.True(album.Valid);
        Assert.Equal(-1, album.IndexAt(0));
        Assert.Equal(0, album.IndexAt(192.9));
        Assert.Equal(0, album.IndexAt(192.999));
        Assert.Equal(1, album.IndexAt(192.9999892290251));
        Assert.Equal(1, album.IndexAt(193));
        Assert.Null(album.Songs[1].Track);
        Assert.Equal(2, album.IndexAt(448));
        Assert.NotNull(album.Songs[2].Track);
        Assert.Equal(-1, album.IndexAt(650));
        Assert.Equal(0, album.IndexAt(4));
    }

    [Fact]
    public async Task UnchapteredAlbumUsesSelectedDurationsAndPreservesTimingOnDisk()
    {
        var result = await Match(new("IU", 600, [], []),
            """[{"query":"A","duration":200},{"query":"B","duration":200},{"query":"C","duration":200}]""",
            "[[0,0],[1,0],[2,0]]", Track("A", 205), Track("B", 195), Track("C", 200));
        Assert.True(result.Estimated);
        Assert.Equal([0d, 205d, 400d], result.Songs.Select(s => s.Start));
        Assert.Equal(600, result.Songs[^1].End);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ListeningMatchStore(folder.FullName);
            result.Songs[1] = result.Songs[1] with { Offset = 1.5, Origin = ListeningOrigin.Manual };
            await store.SaveAsync("album", new(null, 0) { Program = new(result.Songs, true), Origin = ListeningOrigin.AI });
            var restored = await store.ReadAsync("album", CancellationToken.None);
            var album = Assert.IsType<ListeningProgram>(restored?.Program);
            Assert.True(album.Estimated);
            Assert.Equal(1.5, album.Songs[album.IndexAt(300)].Offset);
            Assert.Equal(ListeningOrigin.Manual, album.Songs[1].Origin);
            Assert.Equal("C", album.Songs[2].Track?.Title);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""[{"query":"A","start":0},{"query":"B","start":0}]""")]
    [InlineData("""[{"query":"A","duration":100},{"query":"B","duration":20}]""")]
    [InlineData("""[{"query":"A","start":0},{"query":"B","start":850}]""")]
    [InlineData("""[{"query":"A"},{"query":"B","start":240}]""")]
    [InlineData("UNKNOWN")]
    [InlineData("I cannot determine the song")]
    [InlineData("[]")]
    public async Task InvalidPlansDoNotCreatePhantomChapters(string plan)
    {
        var result = await Match(new("unknown", 480, [], []), plan, "[]");
        Assert.Empty(result.Songs);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[[0,-1]]")]
    [InlineData("[[0,99]]")]
    public async Task ExactCandidateStillNeedsExplicitModelSelection(string ranking)
    {
        var result = await Match(new("IU", 249, [], []), """[{"query":"Blue IU"}]""", ranking, Track("Blue", 249));
        Assert.Null(Assert.Single(result.Songs).Track);
        Assert.Single(result.Candidates);
    }

    [Fact]
    public async Task MalformedRankingIsReportedInsteadOfChoosingACandidate()
        => await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            Match(new("IU", 249, [], []), """[{"query":"Blue IU"}]""", "invalid", Track("Blue", 249)));

    [Fact]
    public async Task InvalidChoiceCannotSelectAnotherSongOrInventAnId()
    {
        var result = await Match(new("IU", 249, [], []), """[{"query":"Blue"}]""", "[[0,99],[1,0]]", Track("Blue", 255));
        Assert.Null(Assert.Single(result.Songs).Track);
        Assert.Single(result.Candidates);
        var wrong = await Match(new("IU", 249, [], []), """[{"query":"Blue"}]""", "[[0,0]]", Track("Blue", 400));
        Assert.Null(Assert.Single(wrong.Songs).Track);
    }

    [Fact]
    public async Task LargePlaylistUsesBoundedRankingBatchesAndKeepsResultsAfterOneLookupFails()
    {
        const int count = 24;
        var chapters = Enumerable.Range(0, count).Select(i => new ListeningCue($"Song {i}", i * 180)).ToArray();
        var recognition = new ListeningRecognition("24 songs", count * 180, chapters, []);
        var calls = 0;
        var progress = 0;
        var matched = await recognition.MatchAsync((prompt, _) =>
        {
            calls++;
            if (calls == 1)
            {
                return Task.FromResult("[" + string.Join(",", chapters.Select(c => $$"""{"query":"{{c.Title}}"}""")) + "]");
            }

            Assert.DoesNotContain("first line", prompt);
            return Task.FromResult("[" + string.Join(",", Enumerable.Range((calls - 2) * 8, 8).Select(i => $"[{i},0]")) + "]");
        }, (query, _, _) => query == "Song 5" ? throw new HttpRequestException()
            : Task.FromResult<IReadOnlyList<ListeningTrack>>([Track(query, 180)]),
            (done, _) => progress = done, CancellationToken.None);
        Assert.Equal(4, calls);
        Assert.Equal(count, progress);
        Assert.Equal(23, matched.Songs.Count(s => s.Track is not null));
        Assert.Null(matched.Songs[5].Track);
        Assert.Equal("Song 23", matched.Songs[^1].Track?.Title);
    }

    [Fact]
    public async Task TranslatedTitleRetriesOriginalAndRejectsExplicitNoMatch()
    {
        var result = await Match(new("IU", 194, [], []), """[{"query":"삐삐","alt":"BBIBBI IU"}]""", "[[0,-1]]", Track("BBIBBI", 194));
        Assert.Null(Assert.Single(result.Songs).Track);
        Assert.Equal("BBIBBI", Assert.Single(result.Candidates).Title);
    }

    [Fact]
    public async Task CancellingMidAlbumStopsFurtherSearchAndRanking()
    {
        using var cts = new CancellationTokenSource();
        var searches = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ListeningRecognition("IU", 480, [], []).MatchAsync(
            (_, _) => Task.FromResult("""[{"query":"A","start":0},{"query":"B","start":240}]"""),
            (_, _, _) =>
            {
                searches++;
                cts.Cancel();
                return Task.FromResult<IReadOnlyList<ListeningTrack>>([]);
            }, (_, _) => { }, cts.Token));
        Assert.Equal(1, searches);
    }
}
