// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Services;
using BiliCopilot.UI.Toolkits;
using System.Net;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningLyricsSourceTests
{
    [Fact]
    public async Task LocalImportReadsBomAndLegacyChineseTextAndRejectsAnOversizedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.LRC");
        try
        {
            const string Content = "[00:01.00]测试";
            foreach (var encoding in new[] { Encoding.Unicode, Encoding.UTF8, CodePagesEncodingProvider.Instance.GetEncoding(936)! })
            {
                await File.WriteAllTextAsync(path, Content, encoding);
                var line = Assert.Single(await ListeningLyricsSource.ReadFileAsync(path, 4, default));
                Assert.Equal("测试", line.Text);
                Assert.Equal(4, line.End);
            }

            await File.WriteAllTextAsync(path, "no timestamps");
            await Assert.ThrowsAsync<InvalidDataException>(() => ListeningLyricsSource.ReadFileAsync(path, 4, default));
            await File.WriteAllTextAsync(path, Content + new string(' ', 2 * 1024 * 1024));
            await Assert.ThrowsAsync<InvalidDataException>(() => ListeningLyricsSource.ReadFileAsync(path, 4, default));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task OnlyTheEditedQueryIsSentAndTimedVersionsAreRankedLocally()
    {
        const string Response = """
            [
              {"trackName":"Deep Blue River","artistName":"A","duration":123,"syncedLyrics":"[00:01]A"},
              {"trackName":"Blue River","artistName":"B","duration":130,"syncedLyrics":"[00:02]B"},
              {"trackName":"Blue River","artistName":"A","duration":122,"syncedLyrics":"[00:04]C"},
              {"trackName":"Blue River","duration":123,"plainLyrics":"D"},
              {"trackName":"Blue River","duration":123,"instrumental":true,"syncedLyrics":"[00:05]E"},
              {"trackName":"Blue River","duration":123,"syncedLyrics":"bad timing"},
              {"trackName":"X","duration":{},"syncedLyrics":"[00:02]F"},
              null
            ]
            """;
        var handler = new Handler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://lrclib.net/api/search?q=Blue%20River", request.RequestUri!.AbsoluteUri);
            Assert.Contains("Bili.Copilot/", request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Headers.Referrer);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(Json(Response));
        });
        using var http = new HttpClient(handler);

        var tracks = await new ListeningLyricsClient(http).SearchAsync("  Blue River ", 123, default);

        Assert.Equal([122d, 130d, 123d], tracks.Select(track => track.Duration));
        Assert.Equal("A", tracks[0].Artist);
        Assert.Equal(4, tracks[0].Lines[0].Start);
    }

    [Fact]
    public async Task OptionalWordTimingIsUsedOnlyWhenItMatchesTheLyric()
    {
        const string Response = """
            [
              {"trackName":"Test","duration":25,"syncedLyrics":"[00:01.00]A B\n[00:03.00]C",
               "hasWordSync":true,
               "lyricsfile":"lines:\n- text: A B\n  start_ms: 1000\n  end_ms: 2500\n  words:\n  - text: 'A '\n    start_ms: 1000\n  - text: B\n    start_ms: 1750\n- text: C\n  start_ms: 3000\n  end_ms: 4200\n  words:\n  - text: wrong\n    start_ms: 3000\n"}
            ]
            """;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(Response))));

        var track = Assert.Single(await new ListeningLyricsClient(http).SearchAsync("test", 25, default));

        Assert.Equal(2, track.Lines.Count);
        Assert.Equal("A ", track.Lines[0].Words[0].Text);
        Assert.Equal(1.75, track.Lines[0].Words[1].Start);
        Assert.Equal(2.5, track.Lines[0].End);
        Assert.Equal("C", track.Lines[1].Text);
        Assert.Empty(track.Lines[1].Words);
    }

    [Fact]
    public async Task CancelAndEmptyInputDoNotContactService()
    {
        Assert.Empty(await ListeningLyricsSource.SearchAsync("  ", 1, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ListeningLyricsSource.SearchAsync("test", 1, new(true)));
    }

    [Fact]
    public async Task CallerCancellationIsDifferentFromAnHttpTimeout()
    {
        using var cancel = new CancellationTokenSource();
        using var http = new HttpClient(new Handler((_, token) =>
        {
            cancel.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ListeningLyricsClient(http).SearchAsync("test", 1, cancel.Token));

        using var slow = new HttpClient(new Handler((_, _) => throw new TaskCanceledException()));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new ListeningLyricsClient(slow).SearchAsync("test", 1, default));
        Assert.Equal(HttpStatusCode.RequestTimeout, error.StatusCode);
    }

    [Fact]
    public async Task RetryAfterBlocksRapidResubmission()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(60));
            return Task.FromResult(response);
        }));
        var client = new ListeningLyricsClient(http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync("one", 1, default));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync("two", 1, default));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("""{"error":true}""")]
    public async Task BadResponsesDoNotLookLikeAnEmptySearch(string content)
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(content))));
        await Assert.ThrowsAsync<HttpRequestException>(() => new ListeningLyricsClient(http).SearchAsync("test", 1, default));
    }

    [Fact]
    public async Task OneCollectionRuleResolvesDifferentLibraryVersionsAcrossParts()
    {
        const string Response = """
            [
              {"id":81,"trackName":"River","artistName":"Ocean","duration":140,"syncedLyrics":"[00:01]A"},
              {"id":82,"trackName":"Rain","artistName":"Ocean","duration":140,"syncedLyrics":"[00:01]B"}
            ]
            """;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(Response))));
        var client = new ListeningLyricsClient(http);
        const string Pattern = @"^\d+\. (?<artist>.+?) - (?<title>.+)$";
        foreach (var (name, version) in new[] { ("01. Ocean - River", 81L), ("02. Ocean - Rain", 82L) })
        {
            var query = ListeningSongRule.TryExtract(Pattern, name);
            Assert.NotNull(query);
            var tracks = await client.SearchAsync(query, 140, default);
            var match = ListeningMatchStore.SelectExact(tracks, query, 140);
            Assert.Equal(version, match?.LibraryId);
        }
    }

    private static HttpResponseMessage Json(string value)
        => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }
}
