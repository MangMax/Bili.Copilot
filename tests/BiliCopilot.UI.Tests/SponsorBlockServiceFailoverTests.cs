// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using System.Text;
using BiliCopilot.UI.SponsorBlock;
using static BiliCopilot.UI.Tests.SponsorTestData;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 空降助手服务的多节点故障切换行为：冷却、切换顺序、自定义隔离与写入目标安全边界.
/// </summary>
public class SponsorBlockServiceFailoverTests
{
    [Fact]
    public async Task GetSegments_NoConfiguredServer_SkipsNetworkAndIsolatesCacheWhenSwitching()
    {
        var handler = new HostRoutingHandler()
            .Respond("first.example", HttpStatusCode.OK, ValidJson)
            .Fail("second.example", HttpStatusCode.NotFound);
        using var client = new HttpClient(handler);
        SponsorServerOptions? options = null;
        using var service = new SponsorBlockService(client, optionsProvider: () => options);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Empty(handler.RequestedHosts);

        options = new("https://first.example/", false);
        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        options = null;
        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        options = new("https://second.example/", false);
        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));

        Assert.Equal(["first.example", "second.example"], handler.RequestedHosts);
    }

    [Fact]
    public async Task GetSegments_PrimaryServerError_FailsOverToAlias()
    {
        // 阻断主节点（5xx），查询应自动切换到备用节点并成功返回片段.
        var handler = new HostRoutingHandler()
            .Fail("bsb.prts.cc", HttpStatusCode.InternalServerError)
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        var segments = await service.GetSegmentsAsync("BV1xx", "168885122");

        Assert.Single(segments);
        Assert.Equal(2, handler.RequestedHosts.Count);
        Assert.Equal("bsb.prts.cc", handler.RequestedHosts[0]);
        Assert.Equal("bsb.mugendaimewtype.com", handler.RequestedHosts[1]);

        // 异常节点进入冷却：下一轮请求直接从备用节点开始.
        handler.Clear();
        _ = await service.GetSegmentsAsync("BV1yy", "168885122");
        var first = Assert.Single(handler.RequestedHosts);
        Assert.Equal("bsb.mugendaimewtype.com", first);
    }

    [Fact]
    public async Task GetSegments_LargeCatalog_BoundsRetriesAndUsesRemainingMirrorsOnNextQuery()
    {
        var registry = new SponsorServerRegistry();
        var nodes = Enumerable.Range(1, 12)
            .Select(i => new SponsorServerNode(new Uri($"https://n{i}.example/")))
            .ToArray();
        Assert.True(registry.TryApplySnapshot(new SponsorServerSnapshot(SponsorServerRegistry.BuiltInVersion + 1, nodes)));
        var handler = new RecordingHandler((request, _) => Task.FromResult(request.RequestUri!.Host == "n5.example"
            ? JsonResponse(BucketJson)
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client, serverRegistry: registry);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(nodes.Take(4).Select(node => node.Address.Host), handler.RequestedUris.Select(uri => uri.Host));

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal("n5.example", Assert.Single(handler.RequestedUris.Skip(4)).Host);
    }

    [Fact]
    public async Task GetSegments_CooledNodeRecovered_AfterCooldownBecomesPrimaryAgain()
    {
        var clock = new FakeTimeProvider();
        var handler = new HostRoutingHandler()
            .Fail("bsb.prts.cc", HttpStatusCode.InternalServerError)
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry(clock);
        var service = new SponsorBlockService(client, serverRegistry: registry);

        _ = await service.GetSegmentsAsync("BV1xx", "168885122");
        Assert.Equal("bsb.mugendaimewtype.com", handler.RequestedHosts[1]);

        // 冷却期内主节点降权；冷却结束后恢复健康顺序.
        clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromTicks(1)));
        handler.Clear();
        handler.Respond("bsb.prts.cc", HttpStatusCode.OK, BucketJson);

        _ = await service.GetSegmentsAsync("BV1zz", "168885122");
        Assert.Equal("bsb.prts.cc", handler.RequestedHosts[0]);
    }

    [Fact]
    public async Task GetSegments_RateLimited_FailsOver()
    {
        var handler = new HostRoutingHandler()
            .Fail("bsb.prts.cc", (HttpStatusCode)429)
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var service = new SponsorBlockService(client, serverRegistry: new SponsorServerRegistry());

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(2, handler.RequestedHosts.Count);
    }

    [Fact]
    public async Task GetSegments_NotFound_DoesNotFailover()
    {
        // 404 是节点明确应答「无数据」，不是节点故障，不应触发切换.
        var handler = new HostRoutingHandler()
            .Fail("bsb.prts.cc", HttpStatusCode.NotFound)
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));

        var host = Assert.Single(handler.RequestedHosts);
        Assert.Equal("bsb.prts.cc", host);
        Assert.Empty(registry.GetCooledNodeAddresses());
    }

    [Fact]
    public async Task GetSegments_CorruptJson_FailsOverAndCools()
    {
        // #279：200 但 JSON 畸形是节点返回坏数据（CDN 污染/中间人篡改/节点 bug），
        // 与 5xx/超时同质——必须冷却并切换，否则受污染节点被永久当作「该视频无片段」.
        var handler = new HostRoutingHandler()
            .Respond("bsb.prts.cc", HttpStatusCode.OK, "{ not valid json [truncated")
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        var segments = await service.GetSegmentsAsync("BV1xx", "168885122");

        Assert.Single(segments);
        Assert.Equal(2, handler.RequestedHosts.Count);
        Assert.Equal("bsb.prts.cc", handler.RequestedHosts[0]);
        Assert.Equal("bsb.mugendaimewtype.com", handler.RequestedHosts[1]);
        Assert.Contains(registry.GetCooledNodeAddresses(), key => key.Contains("bsb.prts.cc"));
    }

    [Fact]
    public async Task GetSegments_EmptyJsonArray_DoesNotFailover()
    {
        // 200 + 空数组 [] 是合法的「该视频无片段」应答，不是节点故障，不应触发切换（既有正确行为保持）.
        var handler = new HostRoutingHandler()
            .Respond("bsb.prts.cc", HttpStatusCode.OK, "[]")
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));

        var host = Assert.Single(handler.RequestedHosts);
        Assert.Equal("bsb.prts.cc", host);
        Assert.Empty(registry.GetCooledNodeAddresses());
    }

    [Fact]
    public async Task GetSegments_TransportError_FailsOverAndCools()
    {
        var handler = new HostRoutingHandler()
            .Throw("bsb.prts.cc")
            .Respond("bsb.mugendaimewtype.com", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Contains(registry.GetCooledNodeAddresses(), key => key.Contains("bsb.prts.cc"));
    }

    [Fact]
    public async Task GetSegments_BothPrimariesDown_UsesHttpsMirrorsWithoutVideoId()
    {
        var handler = new HostRoutingHandler()
            .Fail("bsb.prts.cc", HttpStatusCode.InternalServerError)
            .Throw("bsb.mugendaimewtype.com")
            .Fail("bsb.konfan.cn", HttpStatusCode.ServiceUnavailable)
            .Respond("bsb.wufeng.site", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(["bsb.prts.cc", "bsb.mugendaimewtype.com", "bsb.konfan.cn", "bsb.wufeng.site"], handler.RequestedHosts);
        Assert.All(handler.RequestedUris, uri => Assert.Equal("/api/skipSegments/ace7", uri.PathAndQuery));
    }

    [Fact]
    public async Task GetSegments_AllNodesDown_ReturnsEmpty()
    {
        var handler = new HostRoutingHandler().FailAll(HttpStatusCode.InternalServerError);
        using var client = new HttpClient(handler);
        using var service = new SponsorBlockService(client);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(4, handler.RequestedHosts.Count);
    }

    [Fact]
    public async Task GetSegments_AllHttpsDown_MirrorDisabled_DoesNotUsePlaintext()
    {
        // 默认（镜像关闭）：官方 HTTPS 节点全部失联时查询失败，但绝不触碰明文镜像.
        var handler = new HostRoutingHandler().FailAll(HttpStatusCode.InternalServerError);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.All(handler.RequestedUris, uri => Assert.Equal("https", uri.Scheme));
    }

    [Fact]
    public async Task GetSegments_AllHttpsDown_MirrorEnabled_ReadsViaMirror()
    {
        // 镜像开关开启后，只读查询允许回退到官方明文镜像兜底.
        var handler = new HostRoutingHandler()
            .Respond("mirror.example", HttpStatusCode.OK, BucketJson);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        foreach (var node in registry.CurrentSnapshot.Nodes)
        {
            handler.Fail(node.Address.Host, HttpStatusCode.InternalServerError);
        }

        Assert.True(registry.TryApplySnapshot(new SponsorServerSnapshot(2,
            [.. registry.CurrentSnapshot.Nodes, new(new Uri("http://mirror.example/"))])));
        var service = new SponsorBlockService(
            client,
            serverRegistry: registry,
            optionsProvider: () => new SponsorServerOptions(null, AllowHttpMirrorFallback: true));

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal("http", handler.RequestedUris[^1].Scheme);

        var writeTarget = registry.GetWriteTarget(null);
        Assert.Equal("https", writeTarget.Scheme);
    }

    [Fact]
    public async Task GetSegments_WriteTargetNeverPlaintext_AcrossCooldownPermutations()
    {
        // 遍历所有节点冷却组合，写入目标在任何情况下都不是明文 HTTP 节点.
        var nodes = new[]
        {
            new Uri(SponsorServerRegistry.DefaultPrimaryUrl),
            new Uri(SponsorServerRegistry.OfficialAliasUrl),
            new Uri("http://mirror.example/"),
        };
        for (var mask = 0; mask < 8; mask++)
        {
            var registry = new SponsorServerRegistry();
            Assert.True(registry.TryApplySnapshot(new SponsorServerSnapshot(2,
                [.. registry.CurrentSnapshot.Nodes, new(nodes[2])])));
            for (var bit = 0; bit < nodes.Length; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                {
                    registry.MarkNodeFailed(nodes[bit]);
                }
            }

            var target = registry.GetWriteTarget(null);
            Assert.True(
                string.Equals(target.Scheme, "https", StringComparison.OrdinalIgnoreCase),
                $"冷却组合 {mask} 下写入目标必须保持 HTTPS，实际为 {target}");
        }

        using var client = new HttpClient(new HostRoutingHandler().FailAll(HttpStatusCode.InternalServerError));
        var service = new SponsorBlockService(client, serverRegistry: new SponsorServerRegistry());
        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));
    }

    [Fact]
    public async Task GetSegments_CustomServer_IsolatesRequests()
    {
        // 自定义服务器模式下请求只发往该服务器，失败也不回退到官方节点、不进入冷却.
        var handler = new HostRoutingHandler().FailAll(HttpStatusCode.InternalServerError);
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(
            client,
            serverRegistry: registry,
            optionsProvider: () => new SponsorServerOptions("https://sponsor.example.com", false));

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122"));

        var host = Assert.Single(handler.RequestedHosts);
        Assert.Equal("sponsor.example.com", host);
        Assert.Empty(registry.GetCooledNodeAddresses());
    }

    [Fact]
    public async Task GetSegments_CustomServer_ServesSegments()
    {
        var handler = new HostRoutingHandler().Respond("sponsor.example.com", HttpStatusCode.OK, ValidJson);
        using var client = new HttpClient(handler);
        var service = new SponsorBlockService(
            client,
            serverRegistry: new SponsorServerRegistry(),
            optionsProvider: () => new SponsorServerOptions("https://sponsor.example.com/", false));

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
    }

    [Fact]
    public async Task GetSegments_CallerCancellation_DoesNotCoolNodes()
    {
        // 切换视频导致的取消是调用方行为，不应被记为节点故障.
        var handler = new HostRoutingHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(client, serverRegistry: registry);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));

        Assert.Empty(await service.GetSegmentsAsync("BV1xx", "168885122", cancellation.Token));
        Assert.Empty(registry.GetCooledNodeAddresses());
    }

    [Fact]
    public async Task GetSegments_Timeout_FailsOverToNextNode()
    {
        // 单节点超时应冷却该节点并切换，而不是直接放弃整个查询.
        var handler = new HostRoutingHandler(async (uri, cancellationToken) =>
        {
            if (uri.Host == "bsb.prts.cc")
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(BucketJson, Encoding.UTF8, "application/json"),
            };
        });
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        var service = new SponsorBlockService(
            client,
            serverRegistry: registry,
            requestTimeout: TimeSpan.FromMilliseconds(50));

        Assert.Single(await service.GetSegmentsAsync("BV1xx", "168885122"));
        Assert.Equal(2, handler.RequestedHosts.Count);
        Assert.Contains(registry.GetCooledNodeAddresses(), key => key.Contains("bsb.prts.cc"));
    }

    /// <summary>
    /// 按主机名路由的测试处理器：未显式配置的主机默认返回 404.
    /// </summary>
    private sealed class HostRoutingHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> _routes = new(StringComparer.OrdinalIgnoreCase);
        private Func<Uri, CancellationToken, Task<HttpResponseMessage>>? _customHandler;

        public List<string> RequestedHosts { get; } = [];

        public List<Uri> RequestedUris { get; } = [];

        public HostRoutingHandler()
        {
        }

        public HostRoutingHandler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _customHandler = handler;
        }

        public HostRoutingHandler Respond(string host, HttpStatusCode statusCode, string content)
        {
            _routes[host] = _ => Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json"),
            });
            return this;
        }

        public HostRoutingHandler Fail(string host, HttpStatusCode statusCode)
        {
            _routes[host] = _ => Task.FromResult(new HttpResponseMessage(statusCode));
            return this;
        }

        public HostRoutingHandler Throw(string host)
        {
            _routes[host] = _ => throw new HttpRequestException("连接被重置");
            return this;
        }

        public HostRoutingHandler FailAll(HttpStatusCode statusCode)
        {
            _customHandler = (_, _) => Task.FromResult(new HttpResponseMessage(statusCode));
            return this;
        }

        public void Clear()
        {
            RequestedHosts.Clear();
            RequestedUris.Clear();
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            RequestedHosts.Add(uri.Host);
            RequestedUris.Add(uri);

            if (_customHandler is not null)
            {
                return _customHandler(uri, cancellationToken);
            }

            if (_routes.TryGetValue(uri.Host, out var route))
            {
                return route(cancellationToken);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
