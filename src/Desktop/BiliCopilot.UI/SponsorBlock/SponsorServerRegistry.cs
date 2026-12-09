// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手官方服务器节点注册表：管理节点清单、故障冷却、OTA 动态更新与自定义服务器规范化.
/// <para>
/// 该类不依赖 WinUI，时钟与缓存路径均可注入，是纯逻辑模块，可直接单元测试.
/// </para>
/// <para>
/// 安全边界：官方明文 HTTP 镜像只允许进入只读查询候选（且需用户显式开启），
/// <see cref="GetWriteTarget"/> 在官方模式下结构性不可能返回明文节点；
/// OTA 清单刷新同样只在 HTTPS 节点或加密 CDN 快照上进行.
/// </para>
/// </summary>
public sealed class SponsorServerRegistry
{
    /// <summary>
    /// 官方主节点地址.
    /// </summary>
    public const string DefaultPrimaryUrl = "https://bsbsb.top/";

    /// <summary>
    /// 旧版官方主节点地址（www 前缀），仅用于旧配置迁移识别.
    /// </summary>
    public const string LegacyPrimaryUrl = "https://www.bsbsb.top/";

    /// <summary>
    /// 官方备用域名节点.
    /// </summary>
    public const string OfficialAliasUrl = "https://bsbsb.cc/";

    /// <summary>
    /// 官方明文 HTTP 镜像，只允许只读查询，且默认不启用.
    /// </summary>
    public const string OfficialHttpMirrorUrl = "http://103.236.70.57:9876/";

    /// <summary>
    /// 上游仓库的 OTA 快照地址，官方节点全部失联时经加密 CDN 兜底.
    /// </summary>
    public static readonly Uri UpstreamOtaFallbackUri =
        new("https://cdn.jsdelivr.net/gh/hanydd/BilibiliSponsorBlock@master/ota/servers.json");

    /// <summary>
    /// 内置清单的版本号，OTA 版本必须大于它才会被应用.
    /// </summary>
    public const int BuiltInVersion = 1;

    /// <summary>
    /// 自定义服务器地址的最大长度.
    /// </summary>
    public const int MaxCustomAddressLength = 256;

    private const int MaxOtaNodes = 16;
    private const int MaxOtaPayloadBytes = 64 * 1024;
    private static readonly TimeSpan NodeCooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AutoRefreshSuccessInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan AutoRefreshFailureInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan ManualRefreshMinInterval = TimeSpan.FromSeconds(15);

    private static readonly SponsorServerNode[] BuiltInNodes =
    [
        new("official-primary", new Uri(DefaultPrimaryUrl), "primary"),
        new("official-alias", new Uri(OfficialAliasUrl), "alias"),
        new("official-mirror", new Uri(OfficialHttpMirrorUrl), "mirror"),
    ];

    private readonly TimeProvider _clock;
    private readonly string? _cachePath;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _failedUntil = new(StringComparer.OrdinalIgnoreCase);
    private SponsorServerSnapshot _snapshot;
    private DateTimeOffset _lastAutoAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastAutoSuccessUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastManualAttemptUtc = DateTimeOffset.MinValue;
    private int _autoRefreshRunning;

    /// <summary>
    /// Initializes a new instance of the <see cref="SponsorServerRegistry"/> class.
    /// </summary>
    /// <param name="clock">时钟，便于测试冷却与刷新间隔.</param>
    /// <param name="cachePath">OTA 清单缓存文件路径，为空时只保留内存状态.</param>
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
    /// 按迁移规则解析持久化的自定义服务器值：缺失与空白落到自动模式，
    /// 官方主节点（含旧版 www 前缀）归并为自动模式以获得故障切换，
    /// 损坏值清除后同样按自动模式运行，合法自定义值规范化为统一形式.
    /// </summary>
    /// <param name="persistedValue">持久化的原始值，未写入过时传 <c>null</c>.</param>
    /// <returns>迁移结果，指明生效地址与是否需要回写或清除持久化值.</returns>
    public static SponsorCustomServerMigration ResolvePersistedCustomServer(string? persistedValue)
    {
        if (string.IsNullOrWhiteSpace(persistedValue))
        {
            return new SponsorCustomServerMigration(null, false, null);
        }

        if (!TryNormalizeServerAddress(persistedValue, out var normalized, out _) || normalized is null)
        {
            // 损坏值：清除后按自动模式运行，功能在升级后保持可用.
            return new SponsorCustomServerMigration(null, true, null);
        }

        var canonical = normalized.AbsoluteUri;
        if (string.Equals(canonical, DefaultPrimaryUrl, StringComparison.Ordinal)
            || string.Equals(canonical, LegacyPrimaryUrl, StringComparison.Ordinal))
        {
            // 显式配置官方主节点（含旧 www 形式）等价于自动模式，且自动模式附带故障切换.
            return new SponsorCustomServerMigration(null, true, null);
        }

        var requiresRewrite = !string.Equals(persistedValue.Trim(), canonical, StringComparison.Ordinal);
        return new SponsorCustomServerMigration(canonical, requiresRewrite, canonical);
    }

    /// <summary>
    /// 只读查询请求（GET）的有序候选节点.
    /// 自定义模式下请求隔离在该服务器，不混入官方节点、不参与冷却；
    /// 官方模式按「健康 HTTPS → 冷却中的 HTTPS → 健康 HTTP 镜像 → 冷却中的 HTTP 镜像」排序，
    /// 冷却节点降权而不剔除（全部健康节点失效时仍是兜底），
    /// HTTP 镜像仅在用户显式允许时进入候选.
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

        var now = _clock.GetUtcNow();
        IReadOnlyList<SponsorServerNode> nodes;
        Dictionary<string, DateTimeOffset> cooldowns;
        lock (_gate)
        {
            PruneCooldownsLocked(now);
            nodes = _snapshot.Nodes;
            cooldowns = new Dictionary<string, DateTimeOffset>(_failedUntil, StringComparer.OrdinalIgnoreCase);
        }

        var healthyHttps = new List<Uri>();
        var cooledHttps = new List<Uri>();
        var healthyHttp = new List<Uri>();
        var cooledHttp = new List<Uri>();

        foreach (var node in nodes)
        {
            var isCooled = cooldowns.TryGetValue(node.Address.AbsoluteUri, out var until) && until > now;
            if (node.IsHttps)
            {
                (isCooled ? cooledHttps : healthyHttps).Add(node.Address);
            }
            else if (allowHttpMirrorFallback)
            {
                (isCooled ? cooledHttp : healthyHttp).Add(node.Address);
            }
        }

        var ordered = new List<Uri>(healthyHttps.Count + cooledHttps.Count + healthyHttp.Count + cooledHttp.Count);
        ordered.AddRange(healthyHttps);
        ordered.AddRange(cooledHttps);
        ordered.AddRange(healthyHttp);
        ordered.AddRange(cooledHttp);
        return ordered;
    }

    /// <summary>
    /// 写入操作（投票/提交/标记等）的目标节点.
    /// 官方模式只从 HTTPS 节点中选择，明文 HTTP 镜像结构性不可能成为写入目标；
    /// 唯一的例外是用户显式配置的自定义明文服务器，属用户知情选择.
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

        var httpsCandidates = GetReadCandidates(customServerAddress: null, allowHttpMirrorFallback: false);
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
            return _failedUntil
                .Where(pair => pair.Value > now)
                .Select(pair => pair.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// 尝试应用新的节点清单：节点为空或没有 HTTPS 节点、版本不大于当前版本时拒绝.
    /// 应用成功后清空全部冷却并持久化到缓存文件.
    /// </summary>
    /// <param name="candidate">候选清单.</param>
    /// <returns>清单被应用时返回 <c>true</c>.</returns>
    public bool TryApplySnapshot(SponsorServerSnapshot candidate)
    {
        if (candidate.Nodes.Count == 0 || !candidate.Nodes.Any(n => n.IsHttps))
        {
            return false;
        }

        bool applied;
        lock (_gate)
        {
            if (candidate.Version <= _snapshot.Version)
            {
                return false;
            }

            _snapshot = candidate with { UpdatedUtc = candidate.UpdatedUtc ?? _clock.GetUtcNow() };
            _failedUntil.Clear();
            applied = true;
        }

        if (applied)
        {
            TryPersistCachedSnapshot();
        }

        return applied;
    }

    /// <summary>
    /// 解析 OTA 清单负载，兼容「{"servers":{...}}」信封与直接 payload（含一层 data 嵌套）.
    /// 超大、畸形、无 HTTPS 节点或节点超额的负载一律拒绝.
    /// </summary>
    /// <param name="utf8Bytes">UTF-8 负载字节.</param>
    /// <param name="snapshot">解析出的清单.</param>
    /// <returns>负载合法时返回 <c>true</c>.</returns>
    public static bool TryParseOtaPayload(byte[] utf8Bytes, out SponsorServerSnapshot? snapshot)
    {
        snapshot = null;
        if (utf8Bytes is null || utf8Bytes.Length == 0 || utf8Bytes.Length > MaxOtaPayloadBytes)
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(utf8Bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var serversSection = root.TryGetProperty("servers", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
                ? wrapped
                : root;

            var dataElement = serversSection.TryGetProperty("data", out var nestedData) && nestedData.ValueKind == JsonValueKind.Object
                ? nestedData
                : serversSection;

            if (!dataElement.TryGetProperty("version", out var versionProp)
                || versionProp.ValueKind != JsonValueKind.Number
                || !versionProp.TryGetInt32(out var version)
                || version < 1)
            {
                return false;
            }

            if (!dataElement.TryGetProperty("nodes", out var nodesProp)
                || nodesProp.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var nodes = new List<SponsorServerNode>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in nodesProp.EnumerateArray())
            {
                if (nodes.Count >= MaxOtaNodes || item.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                var id = item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                    ? idProp.GetString()?.Trim()
                    : null;
                var address = item.TryGetProperty("address", out var addrProp) && addrProp.ValueKind == JsonValueKind.String
                    ? addrProp.GetString()?.Trim()
                    : null;
                var kind = item.TryGetProperty("kind", out var kindProp) && kindProp.ValueKind == JsonValueKind.String
                    ? kindProp.GetString()?.Trim()
                    : "mirror";

                if (string.IsNullOrWhiteSpace(id)
                    || string.IsNullOrWhiteSpace(address)
                    || string.IsNullOrWhiteSpace(kind)
                    || !TryNormalizeServerAddress(address, out var uri, out _)
                    || uri is null)
                {
                    continue;
                }

                if (seen.Add(uri.AbsoluteUri))
                {
                    nodes.Add(new SponsorServerNode(id, uri, kind));
                }
            }

            if (nodes.Count == 0 || !nodes.Any(n => n.IsHttps))
            {
                return false;
            }

            snapshot = new SponsorServerSnapshot(version, nodes);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 判断当前是否应该调度一次自动 OTA 刷新：
    /// 成功刷新后 24 小时内不重复（全员失联除外），失败后 6 小时内退避.
    /// </summary>
    /// <param name="allHttpsFailed">本轮请求中全部 HTTPS 节点是否都失败了.</param>
    public bool ShouldScheduleAutoRefresh(bool allHttpsFailed)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (_lastAutoSuccessUtc != DateTimeOffset.MinValue
                && now - _lastAutoSuccessUtc < AutoRefreshSuccessInterval
                && !allHttpsFailed)
            {
                return false;
            }

            if (_lastAutoAttemptUtc != DateTimeOffset.MinValue
                && now - _lastAutoAttemptUtc < AutoRefreshFailureInterval)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// 在满足调度条件时后台执行一次自动 OTA 刷新，单发且永不抛出异常.
    /// </summary>
    /// <param name="httpClient">用于请求的客户端.</param>
    /// <param name="allHttpsFailed">本轮请求中全部 HTTPS 节点是否都失败了.</param>
    public void TryScheduleAutoRefresh(HttpClient httpClient, bool allHttpsFailed)
    {
        if (!ShouldScheduleAutoRefresh(allHttpsFailed))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _autoRefreshRunning, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                _ = await RefreshFromOtaAsync(httpClient, allowFallbackSnapshot: allHttpsFailed, isManual: false, cts.Token)
                    .ConfigureAwait(false);
            }
            catch
            {
                // 自动刷新是尽力而为的后台任务，绝不允许影响调用方.
            }
            finally
            {
                _ = Interlocked.Exchange(ref _autoRefreshRunning, 0);
            }
        });
    }

    /// <summary>
    /// 执行一次 OTA 清单刷新：先逐个尝试官方 HTTPS 节点的 /api/ota，
    /// 全部失败且允许兜底时退回上游仓库快照（经加密 CDN），任何情况下不经过明文 HTTP.
    /// </summary>
    /// <param name="httpClient">用于请求的客户端.</param>
    /// <param name="allowFallbackSnapshot">官方节点全部失败时是否允许使用上游快照兜底.</param>
    /// <param name="isManual">是否为用户手动触发（带 15 秒限流）.</param>
    /// <param name="cancellationToken">取消令牌.</param>
    /// <returns>刷新结果.</returns>
    public async Task<SponsorOtaRefreshResult> RefreshFromOtaAsync(
        HttpClient httpClient,
        bool allowFallbackSnapshot,
        bool isManual,
        CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (isManual
                && _lastManualAttemptUtc != DateTimeOffset.MinValue
                && now - _lastManualAttemptUtc < ManualRefreshMinInterval)
            {
                return new SponsorOtaRefreshResult(false, false, _snapshot.Version, "none", "RateLimited");
            }

            if (isManual)
            {
                _lastManualAttemptUtc = now;
            }
            else
            {
                _lastAutoAttemptUtc = now;
            }
        }

        // 1. 优先尝试官方 HTTPS 节点的 /api/ota，OTA 永不走明文 HTTP.
        var httpsNodes = GetReadCandidates(customServerAddress: null, allowHttpMirrorFallback: false);
        foreach (var node in httpsNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var otaUri = new Uri(node, "api/ota");
            var bytes = await TryFetchOtaBytesAsync(httpClient, otaUri, cancellationToken).ConfigureAwait(false);
            if (bytes is not null && TryParseOtaPayload(bytes, out var parsed) && parsed is not null)
            {
                var updated = TryApplySnapshot(parsed);
                lock (_gate)
                {
                    _lastAutoSuccessUtc = _clock.GetUtcNow();
                }

                return new SponsorOtaRefreshResult(updated, true, CurrentSnapshot.Version, "official-ota", updated ? "Updated" : "UpToDate");
            }
        }

        // 2. 官方节点全部失联时，退回上游仓库快照（jsDelivr 加密 CDN）.
        if (allowFallbackSnapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = await TryFetchOtaBytesAsync(httpClient, UpstreamOtaFallbackUri, cancellationToken).ConfigureAwait(false);
            if (bytes is not null && TryParseOtaPayload(bytes, out var parsed) && parsed is not null)
            {
                var updated = TryApplySnapshot(parsed);
                lock (_gate)
                {
                    _lastAutoSuccessUtc = _clock.GetUtcNow();
                }

                return new SponsorOtaRefreshResult(updated, true, CurrentSnapshot.Version, "upstream-snapshot", updated ? "Updated" : "UpToDate");
            }
        }

        return new SponsorOtaRefreshResult(false, false, CurrentSnapshot.Version, "none", "Unreachable");
    }

    private static async Task<byte[]?> TryFetchOtaBytesAsync(HttpClient http, Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (bytes.Length + read > MaxOtaPayloadBytes)
                {
                    return null;
                }

                await bytes.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            return bytes.ToArray();
        }
        catch
        {
            return null;
        }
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
            var bytes = File.ReadAllBytes(_cachePath);
            if (TryParseOtaPayload(bytes, out var parsed) && parsed is not null && parsed.Version > _snapshot.Version)
            {
                _snapshot = parsed;
            }
        }
        catch
        {
            // 缓存损坏时静默回退到内置官方节点.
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

            SponsorServerSnapshot snapshot;
            lock (_gate)
            {
                snapshot = _snapshot;
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                // 缓存格式与 OTA 负载同构，复用同一解析器加载.
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", 1);
                writer.WriteStartObject("data");
                writer.WriteNumber("version", snapshot.Version);
                writer.WriteStartArray("nodes");
                foreach (var node in snapshot.Nodes)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", node.Id);
                    writer.WriteString("address", node.Address.AbsoluteUri.TrimEnd('/'));
                    writer.WriteString("kind", node.Kind);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            var tempPath = _cachePath + ".tmp";
            File.WriteAllBytes(tempPath, stream.ToArray());
            File.Move(tempPath, _cachePath, overwrite: true);
        }
        catch
        {
            // 磁盘写入失败只影响下次启动的清单新鲜度，内存中的快照本次会话仍然有效.
        }
    }
}
