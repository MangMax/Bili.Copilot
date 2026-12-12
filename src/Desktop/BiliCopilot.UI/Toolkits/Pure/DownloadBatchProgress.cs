// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 多分P任务的批次进度折算，供单测覆盖口径规则.
/// </summary>
public static class DownloadBatchProgress
{
    internal enum StopState { Paused, Failed, Canceled, Completed }

    // 未回报的计划项也可能仍在等待。整批暂停发生在解析前时甚至还没有分P。
    internal static StopState AfterStop(int total, int visible, int completed, bool hasPending, bool hasFailed)
    {
        if (total == 0 || visible < total || hasPending)
            return StopState.Paused;

        if (hasFailed)
            return StopState.Failed;

        return completed == total ? StopState.Completed : StopState.Canceled;
    }

    /// <summary>
    /// BBDownT 的计划数包含本轮选中的已移除分P。只扣本轮按索引去重的移除数，
    /// 保留尚未回报的等待项和跨轮次保留的行（含已取消项）.
    /// </summary>
    public static int TotalParts(int visibleCount, int pageCount, int removedCount)
        => Math.Max(visibleCount, pageCount - removedCount);

    /// <summary>
    /// 按批次口径计算整批进度（0-100）：已完成分P按整格计入，
    /// 未完成的分P各自按已传字节分数（0-1）折算后求和。
    /// 该口径与分P字节行同源，批次内单调递增：
    /// 换分P时不会从 99% 回跳到 0%，暂停在下一分P开头时也不会出现
    /// 「0 B 字节行配 97% 进度条」的硬矛盾.
    /// </summary>
    /// <param name="completedParts">已完成（含本地已存在）的分P数量.</param>
    /// <param name="totalParts">整批分P总数.</param>
    /// <param name="partFractions">各未完成分P的已传字节分数（0-1），等待中的分P为 0.</param>
    public static double Calculate(int completedParts, int totalParts, IEnumerable<double> partFractions)
    {
        if (totalParts <= 0)
        {
            return 0;
        }

        var fractions = partFractions.Sum(fraction => Math.Clamp(fraction, 0, 1));
        return Math.Clamp(100d * (completedParts + fractions) / totalParts, 0, 100);
    }
}
