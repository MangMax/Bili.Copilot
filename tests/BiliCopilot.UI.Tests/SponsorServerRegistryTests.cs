// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using System.Text;
using BiliCopilot.UI.SponsorBlock;

namespace BiliCopilot.UI.Tests;

public class SponsorServerRegistryTests
{
    private static readonly Uri Primary = new(SponsorServerRegistry.DefaultPrimaryUrl);
    private static readonly Uri Alias = new(SponsorServerRegistry.OfficialAliasUrl);
    private static readonly Uri HttpMirror = new(SponsorServerRegistry.OfficialHttpMirrorUrl);

    // ---------- 地址规范化 ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_BlankInput_IsValidAutoMode(string? input)
    {
        Assert.True(SponsorServerRegistry.TryNormalizeServerAddress(input, out var normalized, out _));
        Assert.Null(normalized);
    }

    [Fact]
    public void Normalize_ValidHttps_Canonicalizes()
    {
        Assert.True(SponsorServerRegistry.TryNormalizeServerAddress("HTTPS://Example.COM:443/path", out var normalized, out var isHttps));
        Assert.NotNull(normalized);
        Assert.True(isHttps);
        Assert.Equal("https://example.com/path/", normalized!.AbsoluteUri);
    }

    [Fact]
    public void Normalize_ValidHttp_Accepted()
    {
        Assert.True(SponsorServerRegistry.TryNormalizeServerAddress("http://mirror.local:9876", out var normalized, out var isHttps));
        Assert.False(isHttps);
        Assert.Equal("http://mirror.local:9876/", normalized!.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://user:pw@example.com/")]     // 账号信息
    [InlineData("https://example.com/?a=1")]          // 查询串
    [InlineData("https://example.com/#frag")]         // 片段
    [InlineData("ftp://example.com/")]                // 非 http/https
    [InlineData("example.com")]                       // 相对地址
    [InlineData("https:///")]                         // 无主机
    public void Normalize_InvalidInput_Rejected(string input)
    {
        Assert.False(SponsorServerRegistry.TryNormalizeServerAddress(input, out _, out _));
    }

    [Fact]
    public void Normalize_OverLengthOrControlChars_Rejected()
    {
        var tooLong = "https://" + new string('a', SponsorServerRegistry.MaxCustomAddressLength) + "/";
        Assert.False(SponsorServerRegistry.TryNormalizeServerAddress(tooLong, out _, out _));

        // 首尾空白会被 Trim 吸收，控制字符必须嵌入中间才构成拒绝条件.
        Assert.False(SponsorServerRegistry.TryNormalizeServerAddress("https://exa\tmple.com/", out _, out _));
    }

    [Fact]
    public void Normalize_NonDefaultPort_Preserved()
    {
        Assert.True(SponsorServerRegistry.TryNormalizeServerAddress("https://example.com:8443/", out var normalized, out _));
        Assert.Equal("https://example.com:8443/", normalized!.AbsoluteUri);
    }

    // ---------- 旧版持久化配置迁移 ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Migration_MissingValue_AutoModeWithoutRewrite(string? persisted)
    {
        var migration = SponsorServerRegistry.ResolvePersistedCustomServer(persisted);
        Assert.Null(migration.EffectiveAddress);
        Assert.False(migration.RequiresRewrite);
    }

    [Theory]
    [InlineData("https://www.bsbsb.top/")]   // 旧版 www 主域
    [InlineData("https://www.bsbsb.top")]    // 旧版 www 主域（无尾斜杠）
    [InlineData("https://bsbsb.top")]        // 当前主域（无尾斜杠）
    [InlineData("https://bsbsb.top/")]       // 当前主域
    public void Migration_OfficialPrimary_FoldsIntoAutoMode(string persisted)
    {
        var migration = SponsorServerRegistry.ResolvePersistedCustomServer(persisted);
        Assert.Null(migration.EffectiveAddress);
        Assert.True(migration.RequiresRewrite);
        Assert.Null(migration.RewrittenValue);
    }

    [Fact]
    public void Migration_CorruptedValue_ClearedToAutoMode()
    {
        var migration = SponsorServerRegistry.ResolvePersistedCustomServer("not a valid address @@");
        Assert.Null(migration.EffectiveAddress);
        Assert.True(migration.RequiresRewrite);
        Assert.Null(migration.RewrittenValue);
    }

    [Fact]
    public void Migration_NonCanonicalCustom_NormalizedAndRewritten()
    {
        var migration = SponsorServerRegistry.ResolvePersistedCustomServer("HTTP://MIRROR.Local:9876");
        Assert.Equal("http://mirror.local:9876/", migration.EffectiveAddress);
        Assert.True(migration.RequiresRewrite);
        Assert.Equal("http://mirror.local:9876/", migration.RewrittenValue);
    }

    [Fact]
    public void Migration_CanonicalCustom_KeptWithoutRewrite()
    {
        var migration = SponsorServerRegistry.ResolvePersistedCustomServer("https://sponsor.example.com/");
        Assert.Equal("https://sponsor.example.com/", migration.EffectiveAddress);
        Assert.False(migration.RequiresRewrite);
    }

    // ---------- 只读候选与故障切换排序 ----------

    [Fact]
    public void ReadCandidates_Default_HttpsOnlyWithoutMirror()
    {
        var registry = new SponsorServerRegistry();
        var candidates = registry.GetReadCandidates(null, allowHttpMirrorFallback: false);
        Assert.Equal([Primary, Alias], candidates);
        Assert.DoesNotContain(candidates, uri => uri.Scheme == Uri.UriSchemeHttp);
    }

    [Fact]
    public void ReadCandidates_MirrorEnabled_AppendsHttpMirrorAfterHttps()
    {
        var registry = new SponsorServerRegistry();
        var candidates = registry.GetReadCandidates(null, allowHttpMirrorFallback: true);
        Assert.Equal([Primary, Alias, HttpMirror], candidates);
    }

    [Fact]
    public void ReadCandidates_CooledNode_DemotedButNotRemoved()
    {
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);

        var candidates = registry.GetReadCandidates(null, allowHttpMirrorFallback: false);

        // 冷却只是降权：主节点排在健康备用节点之后，但仍作为兜底保留.
        Assert.Equal([Alias, Primary], candidates);
    }

    [Fact]
    public void ReadCandidates_AllHttpsCooled_MirrorStillLast()
    {
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);
        registry.MarkNodeFailed(Alias);

        var candidates = registry.GetReadCandidates(null, allowHttpMirrorFallback: true);

        Assert.Equal(HttpMirror, candidates[^1]);
        Assert.Equal(3, candidates.Count);
    }

    [Fact]
    public void ReadCandidates_CooldownExpires_NodeHealthyAgain()
    {
        var clock = new FakeTimeProvider();
        var registry = new SponsorServerRegistry(clock);
        registry.MarkNodeFailed(Primary);
        Assert.Equal(Alias, registry.GetReadCandidates(null, false)[0]);

        clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromTicks(1)));

        Assert.Equal(Primary, registry.GetReadCandidates(null, false)[0]);
    }

    [Fact]
    public void ReadCandidates_MarkSucceeded_ClearsCooldown()
    {
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);
        registry.MarkNodeSucceeded(Primary);
        Assert.Equal(Primary, registry.GetReadCandidates(null, false)[0]);
    }

    [Fact]
    public void ReadCandidates_CustomServer_IsolatesToSingleCandidate()
    {
        var registry = new SponsorServerRegistry();
        var candidates = registry.GetReadCandidates("https://sponsor.example.com", allowHttpMirrorFallback: true);
        var candidate = Assert.Single(candidates);
        Assert.Equal("https://sponsor.example.com/", candidate.AbsoluteUri);
    }

    [Fact]
    public void ReadCandidates_InvalidCustomServer_ReturnsEmpty()
    {
        var registry = new SponsorServerRegistry();
        Assert.Empty(registry.GetReadCandidates("not valid @@", allowHttpMirrorFallback: true));
    }

    // ---------- 写入目标安全边界 ----------

    [Fact]
    public void WriteTarget_Default_IsHttpsPrimary()
    {
        var registry = new SponsorServerRegistry();
        Assert.Equal(Primary, registry.GetWriteTarget(null));
    }

    [Fact]
    public void WriteTarget_PrimaryCooled_FallsToHttpsAlias()
    {
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);
        var target = registry.GetWriteTarget(null);
        Assert.Equal(Alias, target);
        Assert.Equal(Uri.UriSchemeHttps, target.Scheme);
    }

    [Fact]
    public void WriteTarget_AllHttpsCooled_MirrorFallbackEnabled_NeverPlaintext()
    {
        // 最恶劣场景：全部 HTTPS 节点冷却，且用户开启了 HTTP 镜像只读回退。
        // 写入目标仍必须是 HTTPS 节点（哪怕在冷却中），绝不落到明文镜像.
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);
        registry.MarkNodeFailed(Alias);
        registry.MarkNodeFailed(HttpMirror);

        // 即使镜像回退开启（该开关只影响读候选），写入目标也不受影响：
        // GetWriteTarget 内部不读取镜像开关，这里用全部失败后的注册表状态直接求证.
        var target = registry.GetWriteTarget(null);
        Assert.Equal(Uri.UriSchemeHttps, target.Scheme);
    }

    [Fact]
    public void WriteTarget_AfterSnapshotWithSingleHttpMirrorNode_StillHttps()
    {
        // OTA 清单里没有 HTTPS 节点时整份清单被拒绝，注册表维持内置 HTTPS 节点.
        var registry = new SponsorServerRegistry();
        var malicious = new SponsorServerSnapshot(2, [new SponsorServerNode("evil", HttpMirror, "mirror")]);
        Assert.False(registry.TryApplySnapshot(malicious));
        Assert.Equal(Uri.UriSchemeHttps, registry.GetWriteTarget(null).Scheme);
    }

    [Fact]
    public void WriteTarget_ExplicitCustomHttp_IsUserChoice()
    {
        // 用户显式配置的自建明文服务器是知情选择，写入按用户指向发送.
        var registry = new SponsorServerRegistry();
        var target = registry.GetWriteTarget("http://mirror.local:9876");
        Assert.Equal("http://mirror.local:9876/", target.AbsoluteUri);
    }

    [Fact]
    public void WriteTarget_CustomHttps_UsesCustom()
    {
        var registry = new SponsorServerRegistry();
        Assert.Equal(new Uri("https://sponsor.example.com/"), registry.GetWriteTarget("https://sponsor.example.com"));
    }

    // ---------- 清单应用与快照 ----------

    [Fact]
    public void ApplySnapshot_RejectsLowerOrEqualVersion()
    {
        var registry = new SponsorServerRegistry();
        var snapshot = CreateSnapshot(SponsorServerRegistry.BuiltInVersion, "https://new.example.com/");
        Assert.False(registry.TryApplySnapshot(snapshot));
    }

    [Fact]
    public void ApplySnapshot_RejectsEmptyNodes()
    {
        var registry = new SponsorServerRegistry();
        Assert.False(registry.TryApplySnapshot(new SponsorServerSnapshot(99, [])));
    }

    [Fact]
    public void ApplySnapshot_HigherVersion_AppliesAndClearsCooldowns()
    {
        var clock = new FakeTimeProvider();
        var registry = new SponsorServerRegistry(clock);
        registry.MarkNodeFailed(Primary);
        Assert.NotEmpty(registry.GetCooledNodeAddresses());

        var replacement = CreateSnapshot(2, "https://node-a.example.com/", "https://node-b.example.com/");
        Assert.True(registry.TryApplySnapshot(replacement));

        Assert.Empty(registry.GetCooledNodeAddresses());
        var candidates = registry.GetReadCandidates(null, false);
        Assert.Equal(new Uri("https://node-a.example.com/"), candidates[0]);
        Assert.Equal(new Uri("https://node-b.example.com/"), candidates[1]);
        Assert.Equal(2, registry.CurrentSnapshot.Version);
        Assert.Equal(clock.GetUtcNow(), registry.CurrentSnapshot.UpdatedUtc);
    }

    [Fact]
    public void ParseOtaPayload_EnvelopeForm_Parses()
    {
        var payload = """
            {"servers":{"version":5,"nodes":[
              {"id":"a","address":"https://a.example.com","kind":"primary"},
              {"id":"b","address":"http://b.example.com:9876","kind":"mirror"}
            ]}}
            """;
        Assert.True(SponsorServerRegistry.TryParseOtaPayload(Encoding.UTF8.GetBytes(payload), out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(5, snapshot!.Version);
        Assert.Equal(2, snapshot.Nodes.Count);
        Assert.Equal("https://a.example.com/", snapshot.Nodes[0].Address.AbsoluteUri);
    }

    [Fact]
    public void ParseOtaPayload_DataNestedForm_Parses()
    {
        var payload = """
            {"schemaVersion":1,"data":{"version":3,"nodes":[
              {"id":"a","address":"https://a.example.com","kind":"primary"}
            ]}}
            """;
        Assert.True(SponsorServerRegistry.TryParseOtaPayload(Encoding.UTF8.GetBytes(payload), out var snapshot));
        Assert.Equal(3, snapshot!.Version);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"version\":0,\"nodes\":[{\"id\":\"a\",\"address\":\"https://a.example.com\",\"kind\":\"primary\"}]}")]
    [InlineData("{\"version\":2,\"nodes\":[]}")]
    [InlineData("{\"version\":2,\"nodes\":[{\"id\":\"a\",\"address\":\"http://only-http.example.com\",\"kind\":\"mirror\"}]}")]
    public void ParseOtaPayload_InvalidPayloads_Rejected(string payload)
    {
        Assert.False(SponsorServerRegistry.TryParseOtaPayload(Encoding.UTF8.GetBytes(payload), out _));
    }

    [Fact]
    public void ParseOtaPayload_OversizePayload_Rejected()
    {
        var big = new byte[64 * 1024 + 1];
        Assert.False(SponsorServerRegistry.TryParseOtaPayload(big, out _));
    }

    [Fact]
    public void ParseOtaPayload_InvalidNodeEntries_SkippedAndDeduped()
    {
        var payload = """
            {"version":4,"nodes":[
              {"id":"good","address":"https://a.example.com","kind":"primary"},
              {"id":"dup","address":"https://a.example.com/","kind":"alias"},
              {"id":"bad","address":"not a uri","kind":"mirror"},
              {"id":"","address":"https://b.example.com","kind":"mirror"},
              {"id":"second","address":"https://b.example.com","kind":"mirror"}
            ]}
            """;
        Assert.True(SponsorServerRegistry.TryParseOtaPayload(Encoding.UTF8.GetBytes(payload), out var snapshot));
        Assert.Equal(2, snapshot!.Nodes.Count);
    }

    [Fact]
    public void CachedSnapshot_RoundtripsAcrossRegistryInstances()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"sb-ota-{Guid.NewGuid():N}.json");
        try
        {
            var first = new SponsorServerRegistry(cachePath: cachePath);
            Assert.True(first.TryApplySnapshot(CreateSnapshot(7, "https://persisted.example.com/")));
            Assert.True(File.Exists(cachePath));

            var second = new SponsorServerRegistry(cachePath: cachePath);
            Assert.Equal(7, second.CurrentSnapshot.Version);
            Assert.Equal(new Uri("https://persisted.example.com/"), second.GetReadCandidates(null, false)[0]);
        }
        finally
        {
            if (File.Exists(cachePath))
            {
                File.Delete(cachePath);
            }
        }
    }

    [Fact]
    public void CachedSnapshot_CorruptedFile_FallsBackToBuiltIn()
    {
        var cachePath = Path.Combine(Path.GetTempPath(), $"sb-ota-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(cachePath, "{ corrupted");
            var registry = new SponsorServerRegistry(cachePath: cachePath);
            Assert.Equal(SponsorServerRegistry.BuiltInVersion, registry.CurrentSnapshot.Version);
            Assert.Equal(Primary, registry.GetReadCandidates(null, false)[0]);
        }
        finally
        {
            if (File.Exists(cachePath))
            {
                File.Delete(cachePath);
            }
        }
    }

    // ---------- OTA 刷新 ----------

    [Fact]
    public async Task RefreshFromOta_OfficialNodeServesPayload_Updates()
    {
        var payload = """
            {"version":9,"nodes":[{"id":"n1","address":"https://n1.example.com","kind":"primary"}]}
            """;
        var handler = new RoutingHandler((uri, _) =>
            uri.AbsolutePath == "/api/ota"
                ? Task.FromResult(JsonResponse(payload))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();

        var result = await registry.RefreshFromOtaAsync(client, allowFallbackSnapshot: true, isManual: false, CancellationToken.None);

        Assert.True(result.Updated);
        Assert.True(result.ReachedSource);
        Assert.Equal("official-ota", result.SourceKind);
        Assert.Equal(9, result.Version);
        // OTA 请求只发往 HTTPS 节点，绝不触碰明文镜像.
        Assert.All(handler.RequestedUris, uri => Assert.Equal(Uri.UriSchemeHttps, uri.Scheme));
    }

    [Fact]
    public async Task RefreshFromOta_OfficialNodesDown_FallsBackToUpstreamSnapshot()
    {
        var payload = """
            {"version":6,"nodes":[{"id":"n1","address":"https://n1.example.com","kind":"primary"}]}
            """;
        var handler = new RoutingHandler((uri, _) =>
            uri.Host == "cdn.jsdelivr.net"
                ? Task.FromResult(JsonResponse(payload))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();

        var result = await registry.RefreshFromOtaAsync(client, allowFallbackSnapshot: true, isManual: false, CancellationToken.None);

        Assert.True(result.Updated);
        Assert.Equal("upstream-snapshot", result.SourceKind);
        Assert.Contains(handler.RequestedUris, uri => uri.Host == "cdn.jsdelivr.net");
        Assert.All(handler.RequestedUris, uri => Assert.Equal(Uri.UriSchemeHttps, uri.Scheme));
    }

    [Fact]
    public async Task RefreshFromOta_AllUnreachable_ReportsUnreachable()
    {
        var handler = new RoutingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();

        var result = await registry.RefreshFromOtaAsync(client, allowFallbackSnapshot: true, isManual: false, CancellationToken.None);

        Assert.False(result.Updated);
        Assert.False(result.ReachedSource);
        Assert.Equal("Unreachable", result.Reason);
    }

    [Fact]
    public async Task RefreshFromOta_ManualRateLimited_Within15Seconds()
    {
        var clock = new FakeTimeProvider();
        var handler = new RoutingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry(clock);

        _ = await registry.RefreshFromOtaAsync(client, false, isManual: true, CancellationToken.None);
        var second = await registry.RefreshFromOtaAsync(client, false, isManual: true, CancellationToken.None);

        Assert.Equal("RateLimited", second.Reason);

        clock.Advance(TimeSpan.FromSeconds(16));
        var third = await registry.RefreshFromOtaAsync(client, false, isManual: true, CancellationToken.None);
        Assert.NotEqual("RateLimited", third.Reason);
    }

    [Fact]
    public async Task AutoRefreshThrottling_24HoursAfterSuccess_6HoursAfterFailure()
    {
        var clock = new FakeTimeProvider();
        var payload = """
            {"version":9,"nodes":[{"id":"n1","address":"https://n1.example.com","kind":"primary"}]}
            """;
        var handler = new RoutingHandler((uri, _) =>
            uri.AbsolutePath == "/api/ota"
                ? Task.FromResult(JsonResponse(payload))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry(clock);

        Assert.True(registry.ShouldScheduleAutoRefresh(allHttpsFailed: false));

        _ = await registry.RefreshFromOtaAsync(client, false, isManual: false, CancellationToken.None);
        Assert.False(registry.ShouldScheduleAutoRefresh(allHttpsFailed: false));

        // 24 小时内不重复刷新，但全员失联时允许提前刷新.
        clock.Advance(TimeSpan.FromHours(23));
        Assert.False(registry.ShouldScheduleAutoRefresh(allHttpsFailed: false));
        Assert.True(registry.ShouldScheduleAutoRefresh(allHttpsFailed: true));

        clock.Advance(TimeSpan.FromHours(2));
        Assert.True(registry.ShouldScheduleAutoRefresh(allHttpsFailed: false));
    }

    [Fact]
    public async Task AutoRefreshThrottling_FailureBackoffSixHours()
    {
        var clock = new FakeTimeProvider();
        var handler = new RoutingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry(clock);

        _ = await registry.RefreshFromOtaAsync(client, false, isManual: false, CancellationToken.None);
        Assert.False(registry.ShouldScheduleAutoRefresh(allHttpsFailed: true));

        clock.Advance(TimeSpan.FromHours(5));
        Assert.False(registry.ShouldScheduleAutoRefresh(allHttpsFailed: true));

        clock.Advance(TimeSpan.FromHours(2));
        Assert.True(registry.ShouldScheduleAutoRefresh(allHttpsFailed: true));
    }

    private static SponsorServerSnapshot CreateSnapshot(int version, params string[] addresses)
        => new(version, [.. addresses.Select((address, index) =>
            new SponsorServerNode($"node-{index}", new Uri(address), "primary"))]);

    private static HttpResponseMessage JsonResponse(string content)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        };

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    private sealed class RoutingHandler(Func<Uri, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUris.Add(request.RequestUri!);
            return handler(request.RequestUri!, cancellationToken);
        }
    }
}
