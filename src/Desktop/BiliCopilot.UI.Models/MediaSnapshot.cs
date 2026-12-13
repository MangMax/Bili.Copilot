// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Models;

/// <summary>
/// 视频快照.
/// </summary>
public sealed class MediaSnapshot
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MediaSnapshot"/> class.
    /// </summary>
    public MediaSnapshot(
        VideoInformation video,
        bool isPrivate = false)
    {
        Video = video;
        Type = BiliMediaType.Video;
        IsPrivate = isPrivate;
    }

    public MediaSnapshot(SeasonInformation? season, EpisodeInformation? episode)
    {
        Season = season;
        Episode = episode;
        Type = BiliMediaType.Pgc;
        IsPrivate = false;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MediaSnapshot"/> class.
    /// </summary>
    /// <param name="live">直播间信息.</param>
    /// <remarks>
    /// 直播没有时长与终点，因此天然按"无痕播放"处理：不写观看历史，也不续播。
    /// </remarks>
    public MediaSnapshot(LiveInformation live)
    {
        Live = live;
        Type = BiliMediaType.Live;
        IsPrivate = true;
    }

    public MediaSnapshot(string localPath, string localTitle)
    {
        LocalPath = localPath;
        LocalTitle = localTitle;
        Type = BiliMediaType.Downloaded;
        IsPrivate = true;
    }

    public string? LocalPath { get; }

    public string? LocalTitle { get; }

    public Uri? LocalCover { get; init; }

    public string? LocalDanmakuPath { get; init; }

    public string? LocalSubtitlePath { get; init; }

    public IReadOnlyList<DownloadedPlaybackVersion>? LocalVersions { get; init; }

    /// <summary>
    /// 视频信息.
    /// </summary>
    public VideoInformation? Video { get; set; }

    /// <summary>
    /// 直播间信息.
    /// </summary>
    public LiveInformation? Live { get; }

    /// <summary>
    /// 电视剧.
    /// </summary>
    public SeasonInformation? Season { get; set; }

    /// <summary>
    /// 剧集.
    /// </summary>
    public EpisodeInformation? Episode { get; set; }

    /// <summary>
    /// 无痕播放（不上报历史记录）.
    /// </summary>
    public bool IsPrivate { get; }

    /// <summary>
    /// 媒体类型.
    /// </summary>
    public BiliMediaType Type { get; set; }

    /// <summary>
    /// 偏好的清晰度.
    /// </summary>
    public int? PreferQuality { get; set; }

    /// <summary>从卡片直接请求独立音轨。</summary>
    public bool StartListening { get; init; }

    /// <summary>
    /// 偏好的起始位置（秒）.
    /// </summary>
    public double? StartPosition { get; set; }

    /// <summary>
    /// 偏好的分P.
    /// </summary>
    public VideoPart? PreferPart { get; set; }

    /// <summary>
    /// 偏好的分 P 序号（从 1 开始，对应链接里的 p= 参数）.
    /// </summary>
    public int? PreferPartNumber { get; set; }

    /// <summary>
    /// 播放列表.
    /// </summary>
    public List<MediaSnapshot>? Playlist { get; set; }
}
