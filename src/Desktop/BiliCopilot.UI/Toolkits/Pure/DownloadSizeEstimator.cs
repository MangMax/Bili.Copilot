// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 根据 DASH 流带宽估算下载文件大小.
/// </summary>
public static class DownloadSizeEstimator
{
    /// <summary>
    /// 估算指定清晰度「视频+最佳音轨」的成品大小（字节）.
    /// 流信息缺少带宽或时长时返回 <c>null</c>，调用方应不显示大小.
    /// </summary>
    /// <param name="info">播放接口返回的 DASH 流信息.</param>
    /// <param name="quality">清晰度.</param>
    /// <param name="preferCodecId">偏好的编码前缀（如 avc/hev/av01）.</param>
    public static long? EstimateVideoBytes(DashMediaInformation? info, int quality, string? preferCodecId)
    {
        if (info is null || info.Duration <= 0)
        {
            return null;
        }

        return EstimateVideoBytes(info, quality, preferCodecId, info.Duration);
    }

    /// <summary>
    /// 估算指定清晰度在自定义时长下的成品大小（字节），用于多分P汇总.
    /// </summary>
    public static long? EstimateVideoBytes(DashMediaInformation? info, int quality, string? preferCodecId, double durationSeconds)
    {
        if (info is null || durationSeconds <= 0)
        {
            return null;
        }

        var candidates = info.Videos?.Where(p => p.Id == quality.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (candidates is not { Count: > 0 })
        {
            return null;
        }

        var video = candidates.FirstOrDefault(p => preferCodecId is not null
                && (p.Codecs?.Contains(preferCodecId, StringComparison.OrdinalIgnoreCase) == true
                    || p.CodecId?.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith(preferCodecId, StringComparison.OrdinalIgnoreCase) == true))
            ?? candidates.OrderByDescending(p => p.Bandwidth).First();
        var audio = info.Audios?.OrderByDescending(p => p.Bandwidth).FirstOrDefault();
        if (video.Bandwidth <= 0)
        {
            return null;
        }

        var bitsPerSecond = (long)video.Bandwidth + (audio?.Bandwidth ?? 0);
        return (long)(bitsPerSecond / 8d * durationSeconds);
    }
}
