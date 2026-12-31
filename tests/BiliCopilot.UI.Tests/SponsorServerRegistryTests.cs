// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using BiliCopilot.UI.SponsorBlock;
using static BiliCopilot.UI.Tests.SponsorTestData;

namespace BiliCopilot.UI.Tests;

public class SponsorServerRegistryTests
{
    private static readonly Uri Primary = new(SponsorServerRegistry.DefaultPrimaryUrl);
    private static readonly Uri Alias = new(SponsorServerRegistry.OfficialAliasUrl);
    private static readonly Uri HttpMirror = new("http://mirror.example/");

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
    [InlineData("https://BSBSB.CC/")]
    [InlineData("http://103.236.70.57:9876/")]
    [InlineData("https://bsbsb.top./api/")]
    public void Migration_RetiredServer_ClearsOldAddress(string persisted)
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
    public void ReadCandidates_Default_HttpsPrimariesThenMirrors()
    {
        var registry = new SponsorServerRegistry();
        var candidates = registry.GetReadCandidates(null, allowHttpMirrorFallback: false);
        Assert.Equal([Primary, Alias, new Uri("https://bsb.konfan.cn/"), new Uri("https://bsb.wufeng.site/")], candidates);
        Assert.Equal(candidates, registry.GetReadCandidates(null, allowHttpMirrorFallback: true));
        Assert.DoesNotContain(candidates, uri => uri.Scheme == Uri.UriSchemeHttp);
    }

    [Fact]
    public void ReadCandidates_MirrorEnabled_AppendsHttpMirrorAfterHttps()
    {
        var registry = new SponsorServerRegistry();
        Assert.True(registry.TryApplySnapshot(CreateSnapshot(2, Primary.AbsoluteUri, Alias.AbsoluteUri, HttpMirror.AbsoluteUri)));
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
        Assert.Equal(Alias, candidates[0]);
        Assert.Equal(Primary, candidates[^1]);
    }

    [Fact]
    public void ReadCandidates_AllHttpsCooled_MirrorStillLast()
    {
        var registry = new SponsorServerRegistry();
        Assert.True(registry.TryApplySnapshot(CreateSnapshot(2, Primary.AbsoluteUri, Alias.AbsoluteUri, HttpMirror.AbsoluteUri)));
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
    public async Task CommunityMirrors_OnlyServeReadsWhenPrimariesAreDown()
    {
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);
        registry.MarkNodeFailed(Alias);
        Assert.Equal("bsb.konfan.cn", registry.GetReadCandidates(null, false)[0].Host);
        Assert.Equal(Primary, registry.GetWriteTarget(null));

        var handler = new RecordingHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = new HttpClient(handler);
        await registry.RefreshAsync(client, manual: true);
        Assert.Equal([Primary.Host, Alias.Host], handler.RequestedUris.Where(uri => uri.AbsolutePath == "/api/mirror/list").Select(uri => uri.Host));
        Assert.DoesNotContain(handler.RequestedUris, uri => uri.Host is "bsb.wufeng.site" or "bsb.konfan.cn");
    }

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
        var registry = new SponsorServerRegistry();
        Assert.True(registry.TryApplySnapshot(CreateSnapshot(2, Primary.AbsoluteUri, Alias.AbsoluteUri, HttpMirror.AbsoluteUri)));
        registry.MarkNodeFailed(Primary);
        registry.MarkNodeFailed(Alias);
        registry.MarkNodeFailed(HttpMirror);

        var target = registry.GetWriteTarget(null);
        Assert.Equal(Uri.UriSchemeHttps, target.Scheme);
    }

    [Fact]
    public void WriteTarget_AfterSnapshotWithSingleHttpMirrorNode_StillHttps()
    {
        var registry = new SponsorServerRegistry();
        var malicious = new SponsorServerSnapshot(2, [new SponsorServerNode(HttpMirror)]);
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

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("""[{"Address":"not a uri"}]""")]
    [InlineData("""[{"Address":"http://plain.example/"}]""")]
    [InlineData("""[{"Address":"https://user@server.example/"}]""")]
    [InlineData("""[{"Address":"https://server.example/path"}]""")]
    public void CachedSnapshot_InvalidNodesFallBackToBuiltIn(string nodes)
    {
        var cache = Path.GetTempFileName();
        try
        {
            var clock = new FakeTimeProvider();
            File.WriteAllText(cache, $$"""{"Version":5,"UpdatedUtc":"{{clock.GetUtcNow():O}}","Nodes":{{nodes}}}""");

            var registry = new SponsorServerRegistry(clock, cache);
            Assert.Equal(SponsorServerRegistry.BuiltInVersion, registry.CurrentSnapshot.Version);
        }
        finally
        {
            File.Delete(cache);
        }
    }

    [Fact]
    public void CachedSnapshot_RoundtripsAcrossRegistryInstances()
    {
        var cachePath = Path.GetTempFileName();
        try
        {
            var first = new SponsorServerRegistry(cachePath: cachePath);
            Assert.True(first.TryApplySnapshot(CreateSnapshot(7, "https://persisted.example.com/")));
            var second = new SponsorServerRegistry(cachePath: cachePath);
            Assert.Equal(7, second.CurrentSnapshot.Version);
            Assert.Equal(new Uri("https://persisted.example.com/"), second.GetReadCandidates(null, false)[0]);
        }
        finally
        {
            File.Delete(cachePath);
        }
    }

    [Theory]
    [InlineData("{ corrupted")]
    [InlineData("""{"schemaVersion":1,"data":{"version":3,"nodes":[]}}""")]
    public void CachedSnapshot_CorruptedOrObsoleteFile_FallsBackToBuiltIn(string contents)
    {
        var cachePath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(cachePath, contents);
            var registry = new SponsorServerRegistry(cachePath: cachePath);
            Assert.Equal(SponsorServerRegistry.BuiltInVersion, registry.CurrentSnapshot.Version);
            Assert.Equal(Primary, registry.GetReadCandidates(null, false)[0]);
        }
        finally
        {
            File.Delete(cachePath);
        }
    }

    private const string CatalogJson = """
        {"schemaVersion":4,"updatedAt":"2026-12-27","servers":[
            {"role":"mirror","url":"https://shared.example/api/"},
            {"role":"primary","url":"https://bsb.prts.cc"},
            {"role":"mirror","url":"https://catalog.example"},
            {"role":"mirror","url":"https://CATALOG.example/"}
        ]}
        """;
    private const string LiveJson = """
        {"mirrors":[
            {"type":"primary","url":"https://bsb.prts.cc"},
            {"type":"mirror","url":"https://shared.example"},
            {"type":"mirror","url":"https://live.example"}
        ]}
        """;

    [Fact]
    public async Task Refresh_MergesCatalogAndLive_DeduplicatesAndKeepsCooldown()
    {
        var handler = new RecordingHandler((request, _) => Task.FromResult(
            JsonResponse(request.RequestUri!.AbsolutePath == "/api/mirror/list" ? LiveJson : CatalogJson)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        registry.MarkNodeFailed(Primary);

        Assert.Equal(SponsorCatalogRefreshResult.Updated, await registry.RefreshAsync(client, manual: false));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains(new Uri("https://raw.githubusercontent.com/BilibiliSponsorBlock/server_list/main/data/servers.json"), handler.RequestedUris);
        Assert.Contains(new Uri(Primary, "api/mirror/list"), handler.RequestedUris);
        Assert.Equal(["bsb.prts.cc", "shared.example", "live.example", "catalog.example"],
            registry.CurrentSnapshot.Nodes.Select(n => n.Address.Host));
        Assert.Equal(Primary, registry.GetReadCandidates(null, false)[^1]);
        Assert.Equal(Primary, registry.GetWriteTarget(null));
        Assert.True(registry.IsCommunityServer(new Uri("https://catalog.example/api/")));
        Assert.True(registry.IsMirrorRedirect(Primary, new Uri(Primary, "api/skipSegments/ace7"),
            new Uri("https://live.example/api/skipSegments/ace7")));
    }

    [Fact]
    public async Task Refresh_InvalidOrOversizedResponses_TryBothBackupSources()
    {
        var handler = new RecordingHandler((request, _) => Task.FromResult(JsonResponse(request.RequestUri!.Host switch
        {
            "raw.githubusercontent.com" => new string(' ', 128 * 1024) + CatalogJson,
            "nkbe.top" => CatalogJson,
            "bsb.prts.cc" => "{broken",
            "bsb.mugendaimewtype.com" => LiveJson,
            _ => "[]",
        })));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();

        Assert.Equal(SponsorCatalogRefreshResult.Updated, await registry.RefreshAsync(client, manual: true));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Contains(new Uri("https://nkbe.top/bilisponsorblock/servers.v4.json"), handler.RequestedUris);
        Assert.Contains(new Uri(Alias, "api/mirror/list"), handler.RequestedUris);
        Assert.All(handler.RequestedUris, uri => Assert.Equal(Uri.UriSchemeHttps, uri.Scheme));
    }

    [Fact]
    public async Task Refresh_RejectsInsecureAndInvalidEndpointsAndOnlyTrustsPinnedWriters()
    {
        const string payload = """
            {"schemaVersion":4,"updatedAt":"2026-12-30","servers":[
              {"role":"primary","url":"https://reader.example"},
              {"role":"mirror","url":"http://plain.example"},
              {"role":"mirror","url":"https://bsbsb.top"},
              {"role":"mirror","url":"https://127.0.0.1"},
              {"role":"mirror","url":"https://localhost"},
              {"role":"mirror","url":"https://foo.local"},
              {"role":"mirror","url":"https://foo.example:8080"},
              {"role":"mirror","url":"https://foo.example/path"},
              {"role":"mirror","url":"https://user@foo.example"},
              {"role":"mirror","url":"https://foo.example/?q=1"}
            ]}
            """;
        var handler = new RecordingHandler((_, _) => Task.FromResult(JsonResponse(payload)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry();
        Assert.Equal(SponsorCatalogRefreshResult.Partial, await registry.RefreshAsync(client, manual: true));
        Assert.Equal("reader.example", Assert.Single(registry.GetReadCandidates(null, true)).Host);
        Assert.Equal(Primary, registry.GetWriteTarget(null));
    }

    [Fact]
    public async Task Refresh_AutomaticBackoffPreservesSnapshot_ManualRetryIsImmediate()
    {
        var clock = new FakeTimeProvider();
        var fail = false;
        var handler = new RecordingHandler((request, _) => Task.FromResult(fail
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : JsonResponse(request.RequestUri!.AbsolutePath == "/api/mirror/list" ? LiveJson : CatalogJson)));
        using var client = new HttpClient(handler);
        var registry = new SponsorServerRegistry(clock);

        Assert.Equal(SponsorCatalogRefreshResult.Updated, await registry.RefreshAsync(client, manual: true));
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(SponsorCatalogRefreshResult.Cached, await registry.RefreshAsync(client, manual: false));
        Assert.Equal(2, handler.Requests.Count);
        fail = true;
        clock.Advance(TimeSpan.FromMinutes(1));
        var last = registry.CurrentSnapshot;
        Assert.Equal(SponsorCatalogRefreshResult.Failed, await registry.RefreshAsync(client, manual: false));
        Assert.Same(last, registry.CurrentSnapshot);
        Assert.Equal(SponsorCatalogRefreshResult.Cached, await registry.RefreshAsync(client, manual: false));
        Assert.Equal(SponsorCatalogRefreshResult.Failed, await registry.RefreshAsync(client, manual: true));
        fail = false;
        Assert.Equal(SponsorCatalogRefreshResult.Updated, await registry.RefreshAsync(client, manual: true));
        fail = true;
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(SponsorCatalogRefreshResult.Failed, await registry.RefreshAsync(client, manual: false));
        clock.Advance(TimeSpan.FromMinutes(1));
        fail = false;
        Assert.Equal(SponsorCatalogRefreshResult.Updated, await registry.RefreshAsync(client, manual: false));
    }

    [Fact]
    public async Task Refresh_RestoresLargeCatalogOnRestart_RejectsStaleCopyAndReplacesRemovedMirrors()
    {
        var cache = Path.Combine(Path.GetTempPath(), $"catalog-{Guid.NewGuid():N}.json");
        var clock = new FakeTimeProvider();
        var catalog = CatalogJson.Replace("""{"role":"mirror","url":"https://catalog.example"}""",
            string.Join(',', Enumerable.Range(0, 19).Select(i => $"{{\"role\":\"mirror\",\"url\":\"https://n{i}.example\"}}")));
        var live = LiveJson;
        var handler = new RecordingHandler((request, _) => Task.FromResult(
            JsonResponse(request.RequestUri!.AbsolutePath == "/api/mirror/list" ? live : catalog)));
        using var client = new HttpClient(handler);
        try
        {
            var first = new SponsorServerRegistry(clock, cache);
            Assert.Equal(SponsorCatalogRefreshResult.Updated, await first.RefreshAsync(client, manual: true));
            var second = new SponsorServerRegistry(clock, cache);
            Assert.True(second.CurrentSnapshot.Nodes.Count > 16);
            Assert.Equal(SponsorCatalogRefreshResult.Cached, await second.RefreshAsync(client, manual: false));
            catalog = CatalogJson.Replace("2026-12-27", "2026-12-17");
            live = LiveJson.Replace("live.example", "changed.example");
            Assert.Equal(SponsorCatalogRefreshResult.Partial, await second.RefreshAsync(client, manual: true));
            Assert.Contains(second.CurrentSnapshot.Nodes, node => node.Address.Host == "n18.example");
            Assert.DoesNotContain(second.CurrentSnapshot.Nodes, node => node.Address.Host == "live.example");
            Assert.Contains(second.CurrentSnapshot.Nodes, node => node.Address.Host == "changed.example");

            clock.Advance(TimeSpan.FromMinutes(10));
            catalog = CatalogJson;
            live = "{}";
            Assert.Equal(SponsorCatalogRefreshResult.Partial, await second.RefreshAsync(client, manual: false));
            Assert.DoesNotContain(second.CurrentSnapshot.Nodes, node => node.Address.Host == "n18.example");
            Assert.Contains(second.CurrentSnapshot.Nodes, node => node.Address.Host == "changed.example");
            clock.Advance(TimeSpan.FromDays(8));
            Assert.Equal(SponsorServerRegistry.BuiltInVersion, new SponsorServerRegistry(clock, cache).CurrentSnapshot.Version);
        }
        finally
        {
            File.Delete(cache);
        }
    }

    private static SponsorServerSnapshot CreateSnapshot(int version, params string[] addresses)
        => new(version, [.. addresses.Select(address => new SponsorServerNode(new Uri(address)))]);
}
