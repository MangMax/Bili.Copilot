// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 管理空降助手的节点清单、故障冷却和自定义服务器地址。
/// </summary>
public sealed class SponsorServerRegistry
{
    /// <summary>社区主节点。</summary>
    public const string DefaultPrimaryUrl = "https://bsb.prts.cc/";

    /// <summary>社区备用节点。</summary>
    public const string OfficialAliasUrl = "https://bsb.mugendaimewtype.com/";

    private const string KonfanMirror = "bsb.konfan.cn";
    private const string WufengMirror = "bsb.wufeng.site";

    /// <summary>
    /// 内置清单版本。
    /// </summary>
    public const int BuiltInVersion = 1;

    /// <summary>
    /// 自定义服务器地址的最大长度.
    /// </summary>
    public const int MaxCustomAddressLength = 256;

    private const int MaxCacheBytes = 64 * 1024;
    private static readonly TimeSpan NodeCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AutoRefreshSuccessInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AutoRefreshFailureInterval = TimeSpan.FromMinutes(1);

    private static readonly SponsorServerNode[] BuiltInNodes =
    [
        new(new Uri(DefaultPrimaryUrl)),
        new(new Uri(OfficialAliasUrl)),
        new(new Uri($"https://{KonfanMirror}/")),
        new(new Uri($"https://{WufengMirror}/")),
    ];

    internal bool IsCommunityServer(Uri address)
    {
        var host = address.IdnHost.TrimEnd('.');
        return CurrentSnapshot.Nodes.Any(node => node.Address.IdnHost == host)
            || BuiltInNodes.Any(node => node.Address.IdnHost == host) || IsBuiltInMirror(host);
    }

    // 主站会把哈希查询分流到镜像。只信任上游清单中的 HTTPS 镜像，且不允许更改查询内容。
    internal bool IsMirrorRedirect(Uri server, Uri request, Uri target)
    {
        if (server.AbsoluteUri is not (DefaultPrimaryUrl or OfficialAliasUrl)
            || !target.IsAbsoluteUri || target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort
            || target.UserInfo.Length != 0 || target.Fragment.Length != 0 || target.PathAndQuery != request.PathAndQuery)
        {
            return false;
        }

        var snapshot = CurrentSnapshot;
        return snapshot.Version == BuiltInVersion
            ? IsBuiltInMirror(target.IdnHost)
            : snapshot.Nodes.Any(node => !node.IsPrimary && node.IsHttps && node.Address.IdnHost == target.IdnHost);
    }

    // 首次刷新前识别主站分流和用户手填的社区镜像，避免发送完整 BV 号。
    private static bool IsBuiltInMirror(string host)
        => host is "bsb.liangyixiao.top" or "bsb.tongle.dev" or WufengMirror or "mirror.yqu.moe"
            or KonfanMirror or "bsb.zengjt.com"
            or "bsb.9612306.xyz" or "eo.bsb.9612306.xyz" or "bsb.0doo.dev" or "bsb.rhinelab.top"
            or "bsb.nekoha149.dpdns.org" or "bsbvc.nekoha149.dpdns.org" or "bsb.958008.xyz"
            or "bili.vps-hz2-ali.wzjer.com" or "bsb.cerha.cc.cd" or "120-25-171-215.sslip.io";

    private readonly TimeProvider _clock;
    private readonly string? _cachePath;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _failedUntil = new(StringComparer.OrdinalIgnoreCase);
    private SponsorServerSnapshot _snapshot;
    private DateTimeOffset _nextAutoUtc;
    private Task<SponsorCatalogRefreshResult>? _refreshTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="SponsorServerRegistry"/> class.
    /// </summary>
    /// <param name="clock">时钟，便于测试冷却与刷新间隔.</param>
    /// <param name="cachePath">清单缓存路径，为空时只保留内存状态。</param>
    public SponsorServerRegistry(TimeProvider? clock = null, string? cachePath = null)
    {
        _clock = clock ?? TimeProvider.System;
        _cachePath = cachePath;
        _snapshot = new SponsorServerSnapshot(BuiltInVersion, BuiltInNodes);
        TryLoadCachedSnapshot();
    }

    /// <summary>
    /// 当前生效的节点清单快照.
    /// </summary>
    public SponsorServerSnapshot CurrentSnapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>
    /// 校验并规范化用户输入的自定义服务器地址.
    /// 空白输入合法且返回 <paramref name="normalized"/> = <c>null</c>（自动使用官方节点）.
    /// </summary>
    /// <param name="raw">用户原始输入.</param>
    /// <param name="normalized">规范化后的地址（scheme/host 小写、路径以 / 结尾、去除默认端口）.</param>
    /// <param name="isHttps">规范化地址是否为 HTTPS.</param>
    /// <returns>输入合法时返回 <c>true</c>.</returns>
    public static bool TryNormalizeServerAddress(string? raw, out Uri? normalized, out bool isHttps)
    {
        normalized = null;
        isHttps = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxCustomAddressLength || trimmed.Any(char.IsControl))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // 拒绝账号信息、查询串与片段：服务器地址只应包含协议、主机、端口与路径前缀.
        if (string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if (string.IsNullOrEmpty(path))
        {
            path = "/";
        }
        else if (!path.EndsWith('/'))
        {
            path += "/";
        }

        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.Host.ToLowerInvariant(),
            Path = path,
            Query = string.Empty,
            Fragment = string.Empty,
        };
        if (builder.Uri.IsDefaultPort)
        {
            builder.Port = -1;
        }

        normalized = builder.Uri;
        isHttps = string.Equals(normalized.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        return true;
    }

    /// <summary>
    /// 判断地址是否指向已停服的官方节点，包括旧版配置中的 www 域名。
    /// </summary>
    public static bool IsRetiredServer(Uri address)
        => address.IdnHost.TrimEnd('.') is "bsbsb.top" or "www.bsbsb.top" or "bsbsb.cc" or "103.236.70.57";

    /// <summary>
    /// 清除损坏值和已停服的节点，规范化其余自定义地址。
    /// </summary>
    /// <param name="persistedValue">持久化的原始值，未写入过时传 <c>null</c>.</param>
    /// <returns>迁移结果，指明生效地址与是否需要回写或清除持久化值.</returns>
    public static SponsorCustomServerMigration ResolvePersistedCustomServer(string? persistedValue)
    {
        if (string.IsNullOrWhiteSpace(persistedValue))
        {
            return new SponsorCustomServerMigration(null, false, null);
        }

        if (!TryNormalizeServerAddress(persistedValue, out var normalized, out _) || normalized is null || IsRetiredServer(normalized))
        {
            return new SponsorCustomServerMigration(null, true, null);
        }

        var canonical = normalized.AbsoluteUri;
        var requiresRewrite = !string.Equals(persistedValue.Trim(), canonical, StringComparison.Ordinal);
        return new SponsorCustomServerMigration(canonical, requiresRewrite, canonical);
    }

    /// <summary>
    /// 自定义服务器单独使用。社区节点优先使用 HTTPS，同协议下冷却中的节点排在最后。
    /// </summary>
    /// <param name="customServerAddress">自定义服务器地址（原始输入），为空表示自动模式.</param>
    /// <param name="allowHttpMirrorFallback">是否允许只读回退官方 HTTP 镜像.</param>
    /// <returns>候选基地址列表；自定义地址非法时为空列表.</returns>
    public IReadOnlyList<Uri> GetReadCandidates(string? customServerAddress, bool allowHttpMirrorFallback)
    {
        if (!string.IsNullOrWhiteSpace(customServerAddress))
        {
            return TryNormalizeServerAddress(customServerAddress, out var custom, out _) && custom is not null
                ? new[] { custom }
                : Array.Empty<Uri>();
        }

        return GetCommunityCandidates(allowHttpMirrorFallback, includeMirrors: true);
    }

    private IReadOnlyList<Uri> GetCommunityCandidates(bool allowHttpMirrorFallback, bool includeMirrors)
    {
        lock (_gate)
        {
            PruneCooldownsLocked(_clock.GetUtcNow());
            return _snapshot.Nodes
                .Where(node => (includeMirrors || node.IsPrimary) && (allowHttpMirrorFallback || node.IsHttps))
                .OrderByDescending(node => node.IsHttps)
                .ThenBy(node => _failedUntil.ContainsKey(node.Address.AbsoluteUri))
                .Select(node => node.Address)
                .ToArray();
        }
    }

    /// <summary>
    /// 写入只允许使用内置主站或用户指定的服务器。
    /// </summary>
    /// <param name="customServerAddress">自定义服务器地址（原始输入），为空表示自动模式.</param>
    /// <returns>写入目标基地址.</returns>
    public Uri GetWriteTarget(string? customServerAddress)
    {
        if (!string.IsNullOrWhiteSpace(customServerAddress)
            && TryNormalizeServerAddress(customServerAddress, out var custom, out _)
            && custom is not null)
        {
            return custom;
        }

        var httpsCandidates = GetCommunityCandidates(allowHttpMirrorFallback: false, includeMirrors: false);
        return httpsCandidates.Count > 0 ? httpsCandidates[0] : new Uri(DefaultPrimaryUrl);
    }

    /// <summary>
    /// 记录节点请求成功，解除其冷却.
    /// </summary>
    public void MarkNodeSucceeded(Uri baseUri)
    {
        lock (_gate)
        {
            _failedUntil.Remove(baseUri.AbsoluteUri);
        }
    }

    /// <summary>
    /// 记录节点请求失败（传输错误、5xx、408、429），进入短暂冷却.
    /// </summary>
    public void MarkNodeFailed(Uri baseUri)
    {
        lock (_gate)
        {
            _failedUntil[baseUri.AbsoluteUri] = _clock.GetUtcNow().Add(NodeCooldown);
        }
    }

    /// <summary>
    /// 当前处于冷却中的节点地址集合（已剔除过期冷却），供设置页展示节点状态.
    /// </summary>
    /// <returns>冷却中的节点绝对地址.</returns>
    public IReadOnlySet<string> GetCooledNodeAddresses()
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            PruneCooldownsLocked(now);
            return _failedUntil.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 尝试应用新的节点清单：节点为空或没有 HTTPS 节点、版本不大于当前版本时拒绝.
    /// 保留仍在清单中的节点冷却状态，并持久化清单。
    /// </summary>
    /// <param name="candidate">候选清单.</param>
    /// <returns>清单被应用时返回 <c>true</c>.</returns>
    public bool TryApplySnapshot(SponsorServerSnapshot candidate)
    {
        if (candidate.Nodes.Count == 0 || !candidate.Nodes.Any(n => n.IsHttps))
        {
            return false;
        }

        lock (_gate)
        {
            if (candidate.Version <= _snapshot.Version)
            {
                return false;
            }

            _snapshot = candidate with { UpdatedUtc = candidate.UpdatedUtc ?? _clock.GetUtcNow() };
            foreach (var key in _failedUntil.Keys.Where(key => !candidate.Nodes.Any(n => n.Address.AbsoluteUri == key)).ToArray())
            {
                _failedUntil.Remove(key);
            }
        }

        TryPersistCachedSnapshot();
        return true;
    }

    // 播放和手动刷新共享一次请求，取消等待不会中断其他调用方。
    internal Task<SponsorCatalogRefreshResult> RefreshAsync(HttpClient client, bool manual, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_refreshTask is not { IsCompleted: false })
            {
                if (!manual && _clock.GetUtcNow() < _nextAutoUtc)
                {
                    return Task.FromResult(SponsorCatalogRefreshResult.Cached);
                }

                _refreshTask = Task.Run(() => RefreshCoreAsync(client));
            }

            return _refreshTask.WaitAsync(cancellationToken);
        }
    }

    private async Task<SponsorCatalogRefreshResult> RefreshCoreAsync(HttpClient client)
    {
        SponsorCatalogRefreshResult result;
        try
        {
            var fetch = await SponsorServerCatalog.FetchAsync(client, CurrentSnapshot).ConfigureAwait(false);
            result = fetch.Snapshot is not null && TryApplySnapshot(fetch.Snapshot)
                ? fetch.Result : SponsorCatalogRefreshResult.Failed;
        }
        catch (Exception)
        {
            // 后台刷新失败时沿用上次可用清单，不能影响播放。
            result = SponsorCatalogRefreshResult.Failed;
        }

        lock (_gate)
        {
            _nextAutoUtc = _clock.GetUtcNow() + (result == SponsorCatalogRefreshResult.Failed
                ? AutoRefreshFailureInterval : AutoRefreshSuccessInterval);
        }

        return result;
    }

    private void PruneCooldownsLocked(DateTimeOffset now)
    {
        foreach (var pair in _failedUntil.Where(p => p.Value <= now).Select(p => p.Key).ToArray())
        {
            _failedUntil.Remove(pair);
        }
    }

    private void TryLoadCachedSnapshot()
    {
        if (string.IsNullOrWhiteSpace(_cachePath) || !File.Exists(_cachePath))
        {
            return;
        }

        try
        {
            using var stream = File.OpenRead(_cachePath);
            if (stream.Length > MaxCacheBytes)
            {
                return;
            }

            var parsed = JsonSerializer.Deserialize(stream, SponsorBlockJsonContext.Default.SponsorServerSnapshot);
            var now = _clock.GetUtcNow();
            if (parsed is { Version: > BuiltInVersion, Nodes.Count: > 0 and <= 64 }
                && parsed.UpdatedUtc is { } updated && updated <= now && now - updated < TimeSpan.FromDays(7)
                && parsed.Nodes.All(n => n?.Address is { } address && SponsorServerCatalog.IsValidEndpoint(address)))
            {
                _snapshot = parsed;
                _nextAutoUtc = updated + AutoRefreshSuccessInterval;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or FormatException)
        {
            // 缓存不可用时保留内置节点。
        }
    }

    private void TryPersistCachedSnapshot()
    {
        if (string.IsNullOrWhiteSpace(_cachePath))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_cachePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _cachePath + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(CurrentSnapshot, SponsorBlockJsonContext.Default.SponsorServerSnapshot);
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, _cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写入失败不影响内存中的清单。
        }
    }
}
