// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using System.Text;
using BiliCopilot.UI.SponsorBlock;
using static BiliCopilot.UI.Tests.SponsorTestData;

namespace BiliCopilot.UI.Tests;

public class SponsorBlockServiceTests
{
    [Fact]
    public async Task AutomaticRefresh_DoesNotBlockPlayback_SharesManualRefreshAndUsesNewMirrors()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async (request, token) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.StartsWith("/api/skipSegments/"))
            {
                return uri.Host == "bsb.prts.cc" && uri.AbsolutePath.EndsWith("/ace7")
                    ? Redirect("https://new.example/api/skipSegments/ace7")
                    : JsonResponse(BucketJson);
            }

            started.TrySetResult();
            await release.Task.WaitAsync(token);
            return uri.AbsolutePath == "/api/mirror/list"
                ? JsonResponse("""{"mirrors":[{"type":"primary","url":"https://bsb.prts.cc"},{"type":"mirror","url":"https://new.example"}]}""")
                : JsonResponse("""{"schemaVersion":4,"updatedAt":"2026-12-27","servers":[{"role":"mirror","url":"https://new.example"}]}""");
        });
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, enableAutoServerRefresh: true);

        var playback = service.GetSegmentsAsync("BV1other", "168885122");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(await playback.WaitAsync(TimeSpan.FromSeconds(1)));
        var manual = service.RefreshCommunityServersAsync();
        using var cancellation = new CancellationTokenSource();
        var canceled = service.RefreshCommunityServersAsync(cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        release.SetResult();
        Assert.Equal(SponsorCatalogRefreshResult.Updated, await manual);

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(new Uri("https://new.example/api/skipSegments/ace7"), handler.RequestedUris.Last());
        var results = await service.CheckCommunityServersAsync();
        Assert.Equal(["bsb.prts.cc", "new.example"], results.Select(result => result.Host));
        Assert.All(results, result => Assert.True(result.Available));
        Assert.Equal(2, handler.RequestedUris.Count(uri => !uri.AbsolutePath.StartsWith("/api/skipSegments/")));
    }

    [Fact]
    public async Task CustomMode_DoesNotFetchOrProbeCommunityNodes()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(ValidJson)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, optionsProvider: () => new("https://custom.example", false),
            enableAutoServerRefresh: true);
        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(SponsorCatalogRefreshResult.Cached, await service.RefreshCommunityServersAsync());
        Assert.Empty(await service.CheckCommunityServersAsync());
        Assert.Equal("custom.example", Assert.Single(handler.RequestedUris).Host);
    }

    [Fact]
    public async Task GetSegmentsAsync_LegacyCustomServer_SendsOnlyBvidAndCid()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(ValidJson)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, optionsProvider: () => new("https://custom.example/api/", false));

        _ = await service.GetSegmentsAsync("BV1xx411c7mD", "168885122");

        var request = Assert.Single(handler.Requests);
        var requestedUri = request.RequestUri;
        Assert.NotNull(requestedUri);
        Assert.Equal("https", requestedUri.Scheme);
        Assert.Equal("custom.example", requestedUri.Host);
        Assert.Equal("/api/skipSegments", requestedUri.AbsolutePath);

        var query = System.Web.HttpUtility.ParseQueryString(requestedUri.Query);
        Assert.Equal(2, query.Count);
        Assert.Equal("BV1xx411c7mD", query["videoID"]);
        Assert.Equal("168885122", query["cid"]);

        Assert.False(request.Headers.Contains("Cookie"));
        Assert.False(request.Headers.Contains("Authorization"));
    }

    [Fact]
    public async Task CommunityQuery_SendsOnlyHashPrefix_AndRequiresMatchingVideoAndPart()
    {
        const string response = """
            [
              {"videoID":"BV1other","segments":[{"cid":"123","segment":[10,20]}]},
              {"videoID":"BV1xx","segments":[
                {"cid":123,"segment":[20,30]},
                {"cid":"456","segment":[40,50]},
                {"segment":[60,70]},
                {"cid":"","segment":[80,90]}]}
            ]
            """;
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(response)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        var segment = Assert.Single(await service.GetSegmentsAsync("BV1xx", "123"));
        Assert.Equal(20, segment.Start);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://bsb.prts.cc/api/skipSegments/ace7", request.RequestUri!.AbsoluteUri);
        Assert.Null(request.Headers.Authorization);
        Assert.False(request.Headers.Contains("Cookie"));
    }

    [Fact]
    public async Task CommunityCheck_RejectsFlatPayload_AndPrefersWorkingNode()
    {
        var handler = new RecordingHandler((request, _) => Task.FromResult(
            JsonResponse(request.RequestUri!.Host == "bsb.prts.cc" ? ValidJson : "[]")));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);
        var results = await service.CheckCommunityServersAsync();

        Assert.Equal(4, results.Length);
        Assert.False(results[0].Available);
        Assert.True(results[1].Available);
        Assert.All(handler.Requests, request => Assert.Equal("/api/skipSegments/0000", request.RequestUri!.PathAndQuery));
        await service.GetSegmentsAsync("BV1xx", "123");
        Assert.Equal("bsb.mugendaimewtype.com", handler.Requests.Last().RequestUri!.Host);
    }

    [Theory]
    [InlineData("mirror.yqu.moe")]
    [InlineData("bsb.liangyixiao.top")]
    public async Task CommunityRedirect_CheckAndPlaybackFollowTheSameHashOnListedMirror(string mirror)
    {
        var handler = new RecordingHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            return Task.FromResult(uri.Host == "bsb.prts.cc"
                ? Redirect($"https://{mirror}{uri.AbsolutePath}")
                : JsonResponse(BucketJson));
        });
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        var results = await service.CheckCommunityServersAsync();
        Assert.True(results[0].Available);
        Assert.Contains(new Uri($"https://{mirror}/api/skipSegments/0000"), handler.RequestedUris);
        handler.Requests.Clear();

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(["bsb.prts.cc", mirror], handler.RequestedUris.Select(uri => uri.Host));
        Assert.All(handler.RequestedUris, uri => Assert.Equal("/api/skipSegments/ace7", uri.PathAndQuery));
    }

    [Theory]
    [InlineData("http://mirror.yqu.moe/api/skipSegments/ace7")]
    [InlineData("https://unlisted.example/api/skipSegments/ace7")]
    [InlineData("https://mirror.yqu.moe:8443/api/skipSegments/ace7")]
    [InlineData("https://user@mirror.yqu.moe/api/skipSegments/ace7")]
    [InlineData("https://mirror.yqu.moe/api/skipSegments/ffff")]
    [InlineData("https://mirror.yqu.moe/api/skipSegments/ace7?extra=1")]
    [InlineData("/api/skipSegments/ace7")]
    public async Task CommunityRedirect_InvalidLocationFallsBackToSecondPrimary(string location)
    {
        var handler = new RecordingHandler((request, _) => Task.FromResult(request.RequestUri!.Host == "bsb.prts.cc"
            ? Redirect(location)
            : JsonResponse(BucketJson)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(["bsb.prts.cc", "bsb.mugendaimewtype.com"], handler.RequestedUris.Select(uri => uri.Host));
    }

    [Theory]
    [InlineData("https://custom.example/")]
    [InlineData("https://bsb.prts.cc/")]
    [InlineData("https://bsb.prts.cc/api/")]
    public async Task CustomServer_DoesNotFollowRedirectsEvenToCommunityMirror(string server)
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(Redirect("https://mirror.yqu.moe/api/skipSegments/ace7")));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, optionsProvider: () => new(server, false));

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(new Uri(server).Host, Assert.Single(handler.RequestedUris).Host);
    }

    [Fact]
    public async Task CommunityRedirect_StopsAfterOneHopAndSkipsAlreadyTriedMirrors()
    {
        var handler = new RecordingHandler((request, _) => Task.FromResult(request.RequestUri!.Host switch
        {
            "bsb.prts.cc" or "bsb.mugendaimewtype.com" => Redirect("https://bsb.konfan.cn/api/skipSegments/ace7"),
            "bsb.konfan.cn" => Redirect("https://mirror.yqu.moe/api/skipSegments/ace7"),
            _ => JsonResponse(BucketJson),
        }));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(["bsb.prts.cc", "bsb.konfan.cn", "bsb.mugendaimewtype.com", "bsb.wufeng.site"],
            handler.RequestedUris.Select(uri => uri.Host));
    }

    [Fact]
    public async Task CustomCommunityMirror_UsesHashWithoutSendingVideoOrPart()
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(BucketJson)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, optionsProvider: () => new("https://mirror.yqu.moe/api", false));

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal("https://mirror.yqu.moe/api/skipSegments/ace7", Assert.Single(handler.RequestedUris).AbsoluteUri);
    }

    private static HttpResponseMessage Redirect(string location)
        => new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    [Fact]
    public async Task GetSegmentsAsync_ParsesResponse()
    {
        using var client = CreateClient(HttpStatusCode.OK, BucketJson);
        using var service = new SponsorBlockService(client);

        var segments = await service.GetSegmentsAsync("BV1xx", "168885122");

        var segment = Assert.Single(segments);
        Assert.Equal(SponsorBlockCategory.Sponsor, segment.Category);
        Assert.Equal(300.019, segment.Start, 3);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not found")]
    [InlineData(HttpStatusCode.InternalServerError, "boom")]
    [InlineData(HttpStatusCode.OK, "{ not json")]
    public async Task GetSegmentsAsync_UnavailableOrMalformed_ReturnsEmpty(HttpStatusCode status, string body)
    {
        using var client = CreateClient(status, body);
        using var service = new SponsorBlockService(client);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "1"));
    }

    [Fact]
    public async Task GetSegmentsAsync_Timeout_ReturnsEmpty()
    {
        var handler = new RecordingHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, requestTimeout: TimeSpan.FromMilliseconds(50));

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "1"));
    }

    [Theory]
    [InlineData(BucketJson, "168885122", 1)]
    [InlineData(BucketJson, "222", 2)]
    [InlineData("[]", "168885122", 2)]
    public async Task GetSegmentsAsync_CachesOnlyNonEmptyResultsForSamePart(string body, string nextCid, int expectedRequests)
    {
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(body)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        await service.GetSegmentsAsync("BV1xx", "168885122");
        await service.GetSegmentsAsync("BV1xx", nextCid);

        Assert.Equal(expectedRequests, handler.Requests.Count);
    }

    private static HttpClient CreateClient(HttpStatusCode statusCode, string content)
        => new(new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        })));
}
