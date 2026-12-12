// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Resolvers;

internal sealed class VideoMediaSourceResolver(
    IPlayerService playerService,
    IBiliCookiesResolver cookiesResolver,
    IBiliTokenResolver tokenResolver,
    ILogger<VideoMediaSourceResolver> logger) : DashMediaSourceResolver(BiliMediaType.Video)
{
    private VideoPart _part;

    protected override ILogger Logger => logger;

    protected override IBiliCookiesResolver CookiesResolver => cookiesResolver;

    // 作者例外：UP 主本人可以看到未解锁清晰度，其他人只看已解锁的。
    protected override bool IsUploader
        => tokenResolver.GetToken() is { UserId: > 0 } token
            && Snapshot.Video.Publisher?.User?.Id == token.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal bool HasPreviewSource => PlaybackInfo?.PreviewUrls is { Count: > 0 }
        || PlaybackInfo?.Videos is { Count: > 0 };

    public void Initialize(MediaSnapshot snapshot, VideoPart part)
    {
        ResetDashState(snapshot);
        _part = part;
    }

    protected override DashMediaSourceResolver CreateFresh()
    {
        var fresh = new VideoMediaSourceResolver(playerService, cookiesResolver, tokenResolver, logger);
        fresh.Initialize(Snapshot, _part);
        return fresh;
    }

    /// <summary>
    /// 获取视频章节列表.
    /// </summary>
    /// <returns>章节列表，视频未标记章节时为空.</returns>
    /// <remarks>
    /// 数据来自播放接口的 view_points 字段（由 UP 主在 B 站上标记），
    /// 与容器内嵌章节无关，因此 B 站的 DASH 流也能拿到.
    /// </remarks>
    internal async Task<List<VideoChapter>> GetChaptersAsync()
    {
        if (Snapshot is null || _part is null)
        {
            return [];
        }

        try
        {
            var chapters = await playerService.GetVideoChaptersAsync(
                Snapshot.Video.Identifier,
                Convert.ToInt64(_part.Identifier.Id));
            return chapters is null ? [] : [.. chapters];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "获取章节信息失败，将不展示分段进度.");
            return [];
        }
    }

    protected override Task<DashMediaInformation> FetchAsync(CancellationToken cancellationToken)
        => playerService.GetVideoPlayDetailAsync(Snapshot.Video.Identifier, Convert.ToInt64(_part.Identifier.Id), cancellationToken);
}
