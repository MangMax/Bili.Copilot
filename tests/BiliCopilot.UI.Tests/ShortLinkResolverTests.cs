// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.Net;

namespace BiliCopilot.UI.Tests;

public sealed class ShortLinkResolverTests
{
    private static ShortLinkResolver Create(Func<HttpRequestMessage, HttpResponseMessage> answer)
        => new(new StubHandler(answer), TimeSpan.FromSeconds(10));

    private static HttpResponseMessage Redirect(Uri location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = location;
        return response;
    }

    [Fact]
    public async Task InAppRedirectResolvesWithItsParameters()
    {
        using var resolver = Create(_ => Redirect(new Uri("https://www.bilibili.com/video/BV17x411w7KC?t=90&p=2")));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/Ab123Cd"));
        Assert.Equal(ShortLinkOutcome.InApp, result.Outcome);
        Assert.Equal(TextLinkDestinationKind.Video, result.Destination?.Kind);
        Assert.Equal("170001", result.Destination?.Value);
        Assert.Equal(90d, result.Destination?.StartPosition);
        Assert.Equal(2, result.Destination?.PartNumber);
        Assert.Equal(1, result.Hops);
    }

    [Fact]
    public async Task ChainedShortLinksResolveTheFinalPlace()
    {
        var chain = new Dictionary<string, Uri>
        {
            ["/one"] = new Uri("https://b23.tv/two"),
            ["/two"] = new Uri("https://www.bilibili.com/bangumi/play/ep12345"),
        };
        using var resolver = Create(request => Redirect(chain[request.RequestUri!.AbsolutePath]));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/one"));
        Assert.Equal(ShortLinkOutcome.InApp, result.Outcome);
        Assert.Equal(TextLinkDestinationKind.Episode, result.Destination?.Kind);
        Assert.Equal(2, result.Hops);
    }

    [Fact]
    public async Task WebPageRedirectStaysWithTheBrowser()
    {
        using var resolver = Create(_ => Redirect(new Uri("https://example.com/page")));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/x"));
        Assert.Equal(ShortLinkOutcome.WebPage, result.Outcome);
        Assert.Null(result.Destination);
    }

    [Fact]
    public async Task AnswerWithoutLocationIsNoRedirect()
    {
        using var resolver = Create(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/x"));
        Assert.Equal(ShortLinkOutcome.NoRedirect, result.Outcome);
    }

    [Fact]
    public async Task EndlessShortLinksAreTooManyHops()
    {
        using var resolver = Create(_ => Redirect(new Uri("https://b23.tv/next")));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/start"));
        Assert.Equal(ShortLinkOutcome.TooManyHops, result.Outcome);
        Assert.Equal(ShortLinkResolver.MaxRequests, result.Hops);
    }

    [Fact]
    public async Task RequestFailureIsAnErrorNotAnException()
    {
        using var resolver = Create(_ => throw new HttpRequestException("boom"));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/x"));
        Assert.Equal(ShortLinkOutcome.Error, result.Outcome);
        Assert.Equal(nameof(HttpRequestException), result.ErrorType);
    }

    [Fact]
    public async Task HttpAddressesAreAskedOverHttps()
    {
        var schemes = new List<string>();
        using var resolver = Create(request =>
        {
            schemes.Add(request.RequestUri!.Scheme);
            return Redirect(new Uri("https://www.bilibili.com/video/av170001"));
        });
        await resolver.ResolveAsync(new Uri("http://b23.tv/x"));
        Assert.Equal("https", Assert.Single(schemes));
    }

    [Fact]
    public async Task CancellationIsSuperseded()
    {
        using var resolver = Create(_ => throw new OperationCanceledException());
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/x"), source.Token);
        Assert.Equal(ShortLinkOutcome.Superseded, result.Outcome);
    }

    [Fact]
    public async Task SlowAnswersTimeOut()
    {
        using var resolver = new ShortLinkResolver(new StubHandler(async _ =>
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }), TimeSpan.FromMilliseconds(100));
        var result = await resolver.ResolveAsync(new Uri("https://b23.tv/x"));
        Assert.Equal(ShortLinkOutcome.Timeout, result.Outcome);
    }

    [Fact]
    public async Task PressingTheSameLinkTwiceAsksOnce()
    {
        var gate = new ManualResetEventSlim();
        using var resolver = new ShortLinkResolver(new StubHandler(_ =>
        {
            gate.Wait(TimeSpan.FromSeconds(5));
            return Redirect(new Uri("https://www.bilibili.com/video/av170001"));
        }), TimeSpan.FromSeconds(10));
        var requests = new ShortLinkRequests(resolver);
        var key = new object();
        var first = requests.AskAsync(key, new Uri("https://b23.tv/x"));
        var second = await requests.AskAsync(key, new Uri("https://b23.tv/x"));
        Assert.Null(second);
        gate.Set();
        Assert.Equal(ShortLinkOutcome.InApp, (await first)?.Outcome);
    }

    [Fact]
    public async Task OpeningAnotherLinkSupersedesTheAnswer()
    {
        var gate = new ManualResetEventSlim();
        using var resolver = new ShortLinkResolver(new StubHandler(_ =>
        {
            gate.Wait(TimeSpan.FromSeconds(5));
            return Redirect(new Uri("https://www.bilibili.com/video/av170001"));
        }), TimeSpan.FromSeconds(10));
        var requests = new ShortLinkRequests(resolver);
        var waiting = requests.AskAsync(new object(), new Uri("https://b23.tv/x"));
        requests.Void();
        gate.Set();
        Assert.Equal(ShortLinkOutcome.Superseded, (await waiting)?.Outcome);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _sync;
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>>? _async;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) => _sync = answer;

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) => _async = answer;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (_async is not null)
            {
                return await _async(request).WaitAsync(cancellationToken);
            }

            return _sync(request);
        }
    }
}
