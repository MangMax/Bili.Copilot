// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手的单个可跳过片段.
/// </summary>
public sealed class SponsorBlockSegment(
    SponsorBlockCategory category,
    double start,
    double end,
    string? uuid = null)
{
    /// <summary>
    /// 片段类别.
    /// </summary>
    public SponsorBlockCategory Category { get; } = category;

    /// <summary>
    /// 开始时间（秒）.
    /// </summary>
    public double Start { get; } = start;

    /// <summary>
    /// 结束时间（秒）.
    /// </summary>
    public double End { get; } = end;

    /// <summary>片段时长（秒）。</summary>
    public double Duration => End - Start;

    /// <summary>
    /// 片段唯一标识.
    /// </summary>
    public string? Uuid { get; } = uuid;

    /// <summary>
    /// 判断时间区间是否有效.
    /// </summary>
    /// <param name="start">开始时间（秒）.</param>
    /// <param name="end">结束时间（秒）.</param>
    /// <returns>区间有效时返回 <c>true</c>.</returns>
    public static bool IsValidRange(double start, double end)
        => double.IsFinite(start)
            && double.IsFinite(end)
            && start >= 0
            && end > start;
}
