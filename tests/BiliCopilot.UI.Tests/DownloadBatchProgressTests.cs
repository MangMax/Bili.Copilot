using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadBatchProgressTests
{
    [Fact]
    public void CancelingRemainingPartsKeepsResumeOnlyWhileWorkRemains()
    {
        Assert.Equal(34, DownloadBatchProgress.Calculate(1, 4, [0.36, 0, 0]), 5);
        Assert.Equal(DownloadBatchProgress.StopState.Paused, DownloadBatchProgress.AfterStop(4, 4, 1, hasPending: true, hasFailed: false));
        Assert.Equal(DownloadBatchProgress.StopState.Canceled, DownloadBatchProgress.AfterStop(4, 4, 1, hasPending: false, hasFailed: false));
        Assert.Equal(DownloadBatchProgress.StopState.Completed, DownloadBatchProgress.AfterStop(1, 1, 1, hasPending: false, hasFailed: false));
    }

    [Fact]
    public void FailureTakesPriorityOverCancellationButNotWaitingParts()
    {
        Assert.Equal(DownloadBatchProgress.StopState.Paused, DownloadBatchProgress.AfterStop(4, 4, 1, hasPending: true, hasFailed: true));
        Assert.Equal(DownloadBatchProgress.StopState.Failed, DownloadBatchProgress.AfterStop(4, 4, 1, hasPending: false, hasFailed: true));
        Assert.Equal(DownloadBatchProgress.StopState.Paused, DownloadBatchProgress.AfterStop(4, 3, 1, hasPending: false, hasFailed: true));
        Assert.Equal(DownloadBatchProgress.StopState.Paused, DownloadBatchProgress.AfterStop(0, 0, 0, hasPending: false, hasFailed: false));
    }

    [Fact]
    public void ResumeKeepsCanceledAndWaitingPartsUntilExplicitRemoval()
    {
        var total = DownloadBatchProgress.TotalParts(visibleCount: 4, pageCount: 4, removedCount: 0);
        Assert.Equal(4, total);
        Assert.Equal(37.5, DownloadBatchProgress.Calculate(1, total, [0.5, 0, 0]));

        // 取消项移除，暂停项恢复，等待项尚未开始。
        total = DownloadBatchProgress.TotalParts(visibleCount: 3, pageCount: 4, removedCount: 1);
        Assert.Equal(3, total);
        Assert.Equal(50, DownloadBatchProgress.Calculate(1, total, [0.5, 0]));
        Assert.Equal(100, DownloadBatchProgress.Calculate(3, total, []));
    }

    [Fact]
    public void RepeatedReportsForRemovedIndicesLeaveUnreportedPagesInPlan()
    {
        // 与 UI 的快照相同，P7 和 P11 每次回报覆盖旧值。P2 已完成，另有一集未回报。
        var reports = new Dictionary<int, bool>();
        reports[2] = false;
        foreach (var index in new[] { 7, 7, 11, 7, 11 })
        {
            reports[index] = true;
            var total = DownloadBatchProgress.TotalParts(1, 4, reports.Values.Count(removed => removed));
            Assert.Equal(reports.ContainsKey(11) ? 2 : 3, total);
        }
    }

    [Fact]
    public void SubsetRetryRetainsEarlierRowsWithoutSubtractingPastRemovals()
    {
        var total = DownloadBatchProgress.TotalParts(visibleCount: 3, pageCount: 1, removedCount: 0);
        Assert.Equal(3, total);
        Assert.Equal(75, DownloadBatchProgress.Calculate(2, total, [0.25]));
        Assert.Equal(100, DownloadBatchProgress.Calculate(3, total, []));
    }

    [Fact]
    public void RemovingLastCanceledPartLeavesSingleCompletedPartAtFullProgress()
    {
        var total = DownloadBatchProgress.TotalParts(visibleCount: 1, pageCount: 2, removedCount: 1);
        Assert.Equal(1, total);
        Assert.Equal(100, DownloadBatchProgress.Calculate(1, total, []));
    }

    [Fact]
    public void AllRemovedLeavesNoProgress()
    {
        var total = DownloadBatchProgress.TotalParts(visibleCount: 0, pageCount: 2, removedCount: 2);
        Assert.Equal(0, total);
        Assert.Equal(0, DownloadBatchProgress.Calculate(0, total, []));
    }

    [Fact]
    public void CountsCompletedPartsAsWholeUnits()
    {
        var progress = DownloadBatchProgress.Calculate(completedParts: 2, totalParts: 4, [0, 0]);
        Assert.Equal(50, progress);
    }

    [Fact]
    public void AddsInFlightPartByteFraction()
    {
        var progress = DownloadBatchProgress.Calculate(completedParts: 2, totalParts: 4, [0.5, 0]);
        Assert.Equal(62.5, progress);
    }

    [Fact]
    public void PauseAtNextPartStartDoesNotReadAsNearlyDone()
    {
        // 回归：4 分P完成 3 个、第 4 个尚未开始（0 B）时，
        // 批次进度应为 75%，而非引擎页序口径的 97%.
        var progress = DownloadBatchProgress.Calculate(completedParts: 3, totalParts: 4, [0]);
        Assert.Equal(75, progress);
    }

    [Fact]
    public void NeverRegressesAcrossPartBoundary()
    {
        // 换分P瞬间：前一分P字节满分但未标记完成、下一分P为 0，
        // 批次进度连续不回落.
        var beforeSwitch = DownloadBatchProgress.Calculate(completedParts: 0, totalParts: 2, [0.99, 0]);
        var afterSwitch = DownloadBatchProgress.Calculate(completedParts: 1, totalParts: 2, [0]);
        Assert.True(afterSwitch >= beforeSwitch);
    }

    [Fact]
    public void ClampsOutOfRangeFractions()
    {
        var progress = DownloadBatchProgress.Calculate(completedParts: 3, totalParts: 4, [1.5]);
        Assert.Equal(100, progress);
    }

    [Fact]
    public void ZeroTotalYieldsZero()
    {
        Assert.Equal(0, DownloadBatchProgress.Calculate(0, 0, []));
    }
}
