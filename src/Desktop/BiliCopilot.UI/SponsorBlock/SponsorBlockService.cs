// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手片段服务.
/// <para>
/// 只向第三方接口发送 BV 号与 cid，不附带 Cookie、token 或任何账号信息。
/// 网络、超时或解析异常均静默降级为空片段列表，不影响播放.
/// </para>
/// <para>
/// 服务器节点由 <see cref="SponsorServerRegistry"/> 管理：官方节点遇传输错误、
/// 5xx、408、429 时自动切换到下一节点并短暂冷却异常节点；自定义服务器隔离请求、
/// 不参与冷却。明文 HTTP 镜像只在用户显式允许时承载只读查询.
/// </para>
/// </summary>
public sealed partial class SponsorBlockService : IDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _httpClient;
    private readonly SponsorBlockSegmentCache _cache;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _requestTimeout;
    private readonly SponsorServerRegistry _serverRegistry;
    private readonly Func<SponsorServerOptions>? _optionsProvider;
    private readonly bool _enableAutoServerRefresh;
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
    /// <param name="optionsProvider">可选的服务器选项提供器，每次请求时读取最新配置.</param>
    /// <param name="enableAutoServerRefresh">是否允许在请求后调度自动 OTA 清单刷新，默认关闭.</param>
    public SponsorBlockService(
        HttpClient? httpClient = null,
        SponsorBlockSegmentCache? cache = null,
        TimeProvider? timeProvider = null,
        TimeSpan? requestTimeout = null,
        SponsorServerRegistry? serverRegistry = null,
        Func<SponsorServerOptions>? optionsProvider = null,
        bool enableAutoServerRefresh = false)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient();
        _cache = cache ?? new SponsorBlockSegmentCache();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        _serverRegistry = serverRegistry ?? new SponsorServerRegistry(timeProvider);
        _optionsProvider = optionsProvider;
        _enableAutoServerRefresh = enableAutoServerRefresh;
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

        var now = _timeProvider.GetUtcNow();
        if (_cache.TryGet(bvid, cid, now, out var cached))
        {
            return cached;
        }

        try
        {
            return await RequestSegmentsAsync(bvid, cid, now, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 超时、网络错误、取消或解析异常都静默降级，绝不阻塞播放.
            return Array.Empty<SponsorBlockSegment>();
        }
    }

    /// <summary>
    /// 按候选节点顺序请求片段：传输错误、超时、5xx、408、429 切换到下一节点并冷却当前节点；
    /// 其余 HTTP 错误（如 400、404 之外的 4xx）不切换；调用方取消立即放弃且不冷却任何节点.
    /// </summary>
    private async Task<IReadOnlyList<SponsorBlockSegment>> RequestSegmentsAsync(
        string bvid,
        string cid,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var options = _optionsProvider?.Invoke() ?? new SponsorServerOptions(null, false);
        var candidates = _serverRegistry.GetReadCandidates(options.CustomServerAddress, options.AllowHttpMirrorFallback);
        if (candidates.Count == 0)
        {
            return Array.Empty<SponsorBlockSegment>();
        }

        var isOfficialMode = string.IsNullOrWhiteSpace(options.CustomServerAddress);
        var attemptedHttps = 0;
        var anyHttpsSucceeded = false;
        var relativePath = $"api/skipSegments?videoID={Uri.EscapeDataString(bvid)}&cid={Uri.EscapeDataString(cid)}";

        foreach (var candidate in candidates)
        {
            var isHttps = string.Equals(candidate.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
            if (isHttps)
            {
                attemptedHttps++;
            }

            try
            {
                using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutSource.CancelAfter(_requestTimeout);

                var url = new Uri(candidate, relativePath);
                using var response = await _httpClient
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutSource.Token)
                    .ConfigureAwait(false);

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
                {
                    // 节点存活且明确无数据，视为成功应答，不再尝试后续节点.
                    ReportNodeSucceeded(isOfficialMode, candidate, isHttps, ref anyHttpsSucceeded);
                    ScheduleAutoServerRefresh(isOfficialMode, attemptedHttps, anyHttpsSucceeded);
                    return Array.Empty<SponsorBlockSegment>();
                }

                if (!response.IsSuccessStatusCode)
                {
                    var statusCode = (int)response.StatusCode;
                    if (statusCode >= 500 || statusCode is 408 or 429)
                    {
                        ReportNodeFailed(isOfficialMode, candidate);
                        continue;
                    }

                    ScheduleAutoServerRefresh(isOfficialMode, attemptedHttps, anyHttpsSucceeded);
                    return Array.Empty<SponsorBlockSegment>();
                }

                var json = await response.Content.ReadAsStringAsync(timeoutSource.Token).ConfigureAwait(false);
                var parsed = SponsorBlockSegmentParser.ParseWithStatus(json, cid);
                if (parsed.IsCorrupt)
                {
                    // 200 但返回坏数据：与 5xx/超时的节点故障同质，冷却并切换下一节点，
                    // 否则受污染/损坏的节点响应会被永久当作「该视频无片段」（#279）.
                    ReportNodeFailed(isOfficialMode, candidate);
                    continue;
                }

                var segments = parsed.Segments;
                ReportNodeSucceeded(isOfficialMode, candidate, isHttps, ref anyHttpsSucceeded);

                // 只缓存有片段的结果，避免把「暂无数据」长期锁住.
                if (segments.Count > 0)
                {
                    _cache.Set(bvid, cid, segments, now);
                }

                ScheduleAutoServerRefresh(isOfficialMode, attemptedHttps, anyHttpsSucceeded);
                return segments;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 调用方主动取消（切换视频等）：不属于节点故障，不冷却、不切换，直接放弃.
                return Array.Empty<SponsorBlockSegment>();
            }
            catch (OperationCanceledException)
            {
                // 单节点请求超时：冷却该节点并尝试下一节点.
                ReportNodeFailed(isOfficialMode, candidate);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                // 传输层故障：冷却该节点并尝试下一节点.
                ReportNodeFailed(isOfficialMode, candidate);
            }
        }

        ScheduleAutoServerRefresh(isOfficialMode, attemptedHttps, anyHttpsSucceeded);
        return Array.Empty<SponsorBlockSegment>();
    }

    private void ReportNodeSucceeded(bool isOfficialMode, Uri candidate, bool isHttps, ref bool anyHttpsSucceeded)
    {
        if (isHttps)
        {
            anyHttpsSucceeded = true;
        }

        if (isOfficialMode)
        {
            _serverRegistry.MarkNodeSucceeded(candidate);
        }
    }

    private void ReportNodeFailed(bool isOfficialMode, Uri candidate)
    {
        if (isOfficialMode)
        {
            _serverRegistry.MarkNodeFailed(candidate);
        }
    }

    /// <summary>
    /// 官方模式下按需调度后台 OTA 清单刷新：刷新频率由注册表的 24h/6h 闸门控制，
    /// 这里只负责在每次请求后给出触发机会。全部 HTTPS 节点失联时允许快照兜底.
    /// </summary>
    private void ScheduleAutoServerRefresh(bool isOfficialMode, int attemptedHttps, bool anyHttpsSucceeded)
    {
        if (!_enableAutoServerRefresh || !isOfficialMode || attemptedHttps == 0)
        {
            return;
        }

        _serverRegistry.TryScheduleAutoRefresh(_httpClient, allHttpsFailed: !anyHttpsSucceeded);
    }
}
