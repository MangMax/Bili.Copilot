// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;
using System.Security.Cryptography;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手片段服务.
/// 社区节点只接收 BV 号的 SHA-256 前四位，旧版自定义服务器使用 BV 号和 cid。
/// 请求失败时切换社区节点，自定义服务器始终独立使用。查询失败不影响播放。
/// </summary>
public sealed class SponsorBlockService : IDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _httpClient;
    private readonly SponsorBlockSegmentCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _requestTimeout;
    private readonly SponsorServerRegistry _serverRegistry;
    private readonly Func<SponsorServerOptions?>? _optionsProvider;
    private readonly bool _ownsHttpClient;
    private bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SponsorBlockService"/> class.
    /// </summary>
    /// <param name="httpClient">可选的 HTTP 客户端，为空时由服务自行创建.</param>
    /// <param name="cache">可选的片段缓存.</param>
    /// <param name="timeProvider">可选的时钟，便于测试.</param>
    /// <param name="requestTimeout">单次请求超时时间，默认五秒.</param>
    /// <param name="serverRegistry">可选的服务器节点注册表，为空时使用内存态默认注册表.</param>
    /// <param name="optionsProvider">可选的服务器选项提供器，每次请求时读取最新配置，返回 null 表示暂停查询.</param>
    public SponsorBlockService(
        HttpClient? httpClient = null,
        SponsorBlockSegmentCache? cache = null,
        TimeProvider? timeProvider = null,
        TimeSpan? requestTimeout = null,
        SponsorServerRegistry? serverRegistry = null,
        Func<SponsorServerOptions?>? optionsProvider = null)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        _cache = cache ?? new SponsorBlockSegmentCache();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        _serverRegistry = serverRegistry ?? new SponsorServerRegistry(timeProvider);
        _optionsProvider = optionsProvider;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    /// <summary>
    /// 获取指定视频分 P 的可跳过片段.
    /// </summary>
    /// <param name="bvid">视频 BV 号.</param>
    /// <param name="cid">当前分 P 的 cid.</param>
    /// <param name="cancellationToken">取消令牌.</param>
    /// <returns>片段列表；命中缓存时直接返回缓存，任何失败均返回空列表.</returns>
    public async Task<IReadOnlyList<SponsorBlockSegment>> GetSegmentsAsync(
        string? bvid,
        string? cid,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bvid) || string.IsNullOrWhiteSpace(cid))
        {
            return Array.Empty<SponsorBlockSegment>();
        }

        try
        {
            var options = _optionsProvider is null ? new SponsorServerOptions(null, false) : _optionsProvider();
            if (options is null)
            {
                return [];
            }

            var now = _timeProvider.GetUtcNow();
            if (_cache.TryGet(bvid, cid, now, out var cached, options.CustomServerAddress))
            {
                return cached;
            }

            return await RequestSegmentsAsync(bvid, cid, options, now, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 超时、网络错误、取消或解析异常都静默降级，绝不阻塞播放.
            return Array.Empty<SponsorBlockSegment>();
        }
    }

    /// <summary>
    /// 使用固定前缀并行检测社区片段接口，不发送当前视频信息。有效空数组也表示接口可用。
    /// </summary>
    public Task<(string Host, bool Available)[]> CheckCommunityServersAsync(CancellationToken cancellationToken = default)
        => Task.WhenAll(_serverRegistry.CurrentSnapshot.Nodes.Where(node => node.IsHttps).Select(async node =>
        {
            var result = await QueryAsync(node.Address, "api/skipSegments/0000", string.Empty, string.Empty, true, cancellationToken)
                .ConfigureAwait(false);
            var available = result.HasValue && !result.Value.IsCorrupt;
            ReportHealth(node.Address, available);
            return (node.Address.Host, available);
        }));

    private async Task<IReadOnlyList<SponsorBlockSegment>> RequestSegmentsAsync(
        string bvid,
        string cid,
        SponsorServerOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var automatic = string.IsNullOrWhiteSpace(options.CustomServerAddress);
        var candidates = _serverRegistry.GetReadCandidates(options.CustomServerAddress, options.AllowHttpMirrorFallback);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hashed = automatic || SponsorServerRegistry.IsCommunityServer(candidate);
            var path = candidate.AbsolutePath.EndsWith("/api/", StringComparison.OrdinalIgnoreCase) ? "skipSegments" : "api/skipSegments";
            path += hashed
                ? "/" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(bvid)).AsSpan(0, 2))
                : $"?videoID={Uri.EscapeDataString(bvid)}&cid={Uri.EscapeDataString(cid)}";

            var result = await QueryAsync(candidate, path, bvid, cid, hashed, cancellationToken).ConfigureAwait(false);
            if (automatic)
            {
                ReportHealth(candidate, result is not { IsCorrupt: true });
            }

            if (result is null)
            {
                return [];
            }

            if (!result.Value.IsCorrupt)
            {
                var segments = result.Value.Segments;
                if (segments.Count > 0)
                {
                    _cache.Set(bvid, cid, segments, now, options.CustomServerAddress);
                }

                return segments;
            }
        }

        return [];
    }

    // null 表示请求被拒绝或无数据，不再切换节点；传输失败和损坏响应允许重试备用节点。
    private async Task<SponsorBlockParseResult?> QueryAsync(
        Uri server, string path, string bvid, string cid, bool hashed, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            using var response = await _httpClient.GetAsync(new Uri(server, path), timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (int)response.StatusCode is >= 500 or 408 or 429 or < 400
                    ? SponsorBlockParseResult.Corrupt()
                    : null;
            }

            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return hashed
                ? SponsorBlockSegmentParser.ParseBucket(json, bvid, cid)
                : SponsorBlockSegmentParser.ParseWithStatus(json, cid);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SponsorBlockParseResult.Corrupt();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            return SponsorBlockParseResult.Corrupt();
        }
    }

    private void ReportHealth(Uri server, bool available)
    {
        if (available)
        {
            _serverRegistry.MarkNodeSucceeded(server);
        }
        else
        {
            _serverRegistry.MarkNodeFailed(server);
        }
    }
}
