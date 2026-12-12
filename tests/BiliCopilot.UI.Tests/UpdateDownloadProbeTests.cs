// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Update;
using System.Net;
using System.Net.Http.Headers;

namespace BiliCopilot.UI.Tests;

public class UpdateDownloadProbeTests
{
    [Fact]
    public async Task ValidPackageStopsWaitingForHungMirror()
    {
        using var client = new HttpClient(new Handler());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var probes = await UpdateDownloadProbe.RunAsync(client, ["https://test/hung", "https://test/msix"], deadline.Token);

        Assert.False(probes[0].Succeeded);
        Assert.True(probes[1].Succeeded);
        Assert.True(probes[1].SupportsRange);
        Assert.Equal(80000000, probes[1].TotalBytes);
    }

    [Fact]
    public async Task RejectsHtmlTruncatedAndMisalignedResponses()
    {
        using var client = new HttpClient(new Handler());
        var results = await UpdateDownloadProbe.RunAsync(client,
            ["https://test/html", "https://test/short", "https://test/wrong"], CancellationToken.None);
        Assert.All(results, result => Assert.False(result.Succeeded));
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        using var client = new HttpClient(new Handler());
        using var stop = new CancellationTokenSource();
        var task = UpdateDownloadProbe.RunAsync(client, ["https://test/hung"], stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const int size = 512 * 1024;
            Assert.Equal($"bytes=0-{size - 1}", request.Headers.Range!.ToString());
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/hung")
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var body = new byte[path == "/short" ? 16 : size];
            if (path != "/html")
            {
                "PK\x03\x04"u8.CopyTo(body);
            }

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(body) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(path == "/wrong" ? 1 : 0, size - 1, 80000000);
            return response;
        }
    }
}
