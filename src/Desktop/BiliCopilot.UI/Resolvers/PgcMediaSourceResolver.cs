// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Resolvers;

internal sealed class PgcMediaSourceResolver(
    IPlayerService playerService,
    IBiliCookiesResolver cookiesResolver,
    ILogger<PgcMediaSourceResolver> logger) : DashMediaSourceResolver(BiliMediaType.Pgc)
{
    private EpisodeInformation _episode;

    protected override ILogger Logger => logger;

    protected override IBiliCookiesResolver CookiesResolver => cookiesResolver;

    /// <summary>
    /// 上一次播放信息请求被判定为不可用的原因.
    /// </summary>
    internal PgcPlaybackUnavailableReason? UnavailableReason { get; private set; }

    public void Initialize(MediaSnapshot snapshot, EpisodeInformation episode)
    {
        ResetDashState(snapshot);
        _episode = episode;
        UnavailableReason = default;
    }

    protected override DashMediaSourceResolver CreateFresh()
    {
        var fresh = new PgcMediaSourceResolver(playerService, cookiesResolver, logger);
        fresh.Initialize(Snapshot, _episode);
        return fresh;
    }

    /// <summary>
    /// 预取播放信息，把“不可用”的原因留给调用方决定如何提示.
    /// </summary>
    /// <returns>是否拿到了可播放的信息.</returns>
    internal async Task<bool> TryPrepareAsync()
    {
        try
        {
            await LoadMediaInfoAsync();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "准备 {Title} 的播放信息失败", _episode?.Identifier.Title);
            return false;
        }
    }

    protected override async Task<DashMediaInformation> FetchAsync(CancellationToken cancellationToken)
    {
        var generation = SourceGeneration;
        try
        {
            var cid = _episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid);
            var seasonType = _episode.GetExtensionIfNotNull<string>(EpisodeExtensionDataId.SeasonType);
            var information = await playerService.GetPgcPlayDetailAsync(cid.ToString(), _episode.Identifier.Id, seasonType, cancellationToken);
            if (generation != SourceGeneration)
            {
                throw new OperationCanceledException();
            }

            UnavailableReason = default;
            return information;
        }
        catch (PgcPlaybackUnavailableException ex) when (generation == SourceGeneration)
        {
            // 服务端明确判定不可用：保留原因，允许上层区分提示.
            UnavailableReason = ex.Reason;
            logger.LogWarning(ex, "获取 {Title} 播放信息不可用：{Reason}", _episode.Identifier.Title, ex.Reason);
            throw;
        }
        catch (Exception ex) when (generation == SourceGeneration)
        {
            logger.LogError(ex, "获取 {Title} 播放信息失败", _episode.Identifier.Title);
            throw;
        }
    }
}
