// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using System.Text;
using BiliCopilot.UI.SponsorBlock;
using static BiliCopilot.UI.Tests.SponsorTestData;

namespace BiliCopilot.UI.Tests;

public class SponsorBlockServiceTests
{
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

        Assert.Equal(2, results.Length);
        Assert.False(results[0].Available);
        Assert.True(results[1].Available);
        Assert.All(handler.Requests, request => Assert.Equal("/api/skipSegments/0000", request.RequestUri!.PathAndQuery));
        await service.GetSegmentsAsync("BV1xx", "123");
        Assert.Equal("bsb.mugendaimewtype.com", handler.Requests.Last().RequestUri!.Host);
    }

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
