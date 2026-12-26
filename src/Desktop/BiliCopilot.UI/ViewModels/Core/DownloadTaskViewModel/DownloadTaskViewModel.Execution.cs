// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BBDownT.Core.Util;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class DownloadTaskViewModel
{
    internal DownloadQueueItem? QueueItem { get; set; }

    internal bool IsCurrentAccount => QueueItem is null || QueueItem.AccountId == GlobalDependencies.Accounts.CurrentUid;

    internal bool CanManageTask => _run is not null && IsCurrentAccount;

    internal void Invalidate()
    {
        _run = null;
        IsPaused = false;
        CanRetry = false;
        IsSelected = false;
        WeakReferenceMessenger.Default.Send(new DownloadQueueChanged(this));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarIndeterminate), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsPreparing { get; set; }

    /// <summary>
    /// 任务级进度条不定动画的最终开关：排队/解析元数据期（IsPreparing）
    /// 或活动分P处于无字节进度语义的阶段（IsTransferIndeterminate）均为真.
    /// </summary>
    public bool IsBarIndeterminate => IsPreparing || IsTransferIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial double Progress { get; set; }

    /// <summary>
    /// 任务级进度条是否走不定动画：活动分P处于解析/混流等无字节进度语义的阶段时，
    /// 用确定的残留百分比会画出「假进度」，与分P行的不定动画保持同一规则.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarIndeterminate), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsTransferIndeterminate { get; set; }

    public ObservableCollection<DownloadPartRow> Parts { get; } = [];

    internal Dictionary<int, double> PartDurations { get; } = new();

    internal DownloadPartControl? PartControl { get; set; }

    internal WeakReference<DownloadEngine>? DownloadOwner { get; set; }

    private bool _multiPartBatch;

    private (DownloadPlaybackFile? Video, string? Issue) ResolvePartVideo(int index)
    {
        if (_downloadKind != DownloadKind.Video || DownloadOwner?.TryGetTarget(out var owner) != true
            || owner is null || !ReferenceEquals(owner, GlobalDependencies.Accounts.Current?.Get<DownloadEngine>()))
            return default;

        try
        {
            if (GetCompletedVideo(index) is not { } video)
                return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));

            var relative = Path.GetRelativePath(_folder, video.Path);
            if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));

            var match = _resolveMedia(new[] { video.Path }).FirstOrDefault(file => file.PartId == video.Cid
                && !string.IsNullOrWhiteSpace(file.VideoId) && string.Equals(file.Path, video.Path, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartIndexUnavailable))
                : (match, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "读取分集下载文件失败");
            return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));
        }
    }

    private bool _rerunParts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer), nameof(CompactTransferText))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompactTransferText))]
    public partial string SpeedText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompactTransferText))]
    public partial string RemainingText { get; private set; } = string.Empty;

    public string CompactTransferText => (SpeedText.Length > 0 ? $"{SpeedText} · {TransferText}" : TransferText)
        + (RemainingText.Length > 0 ? $" · {RemainingText}" : string.Empty);

    public string ProgressText => $"{Progress:F0}%";

    private bool HasPercent => ShowsProgress && !IsBarIndeterminate && Progress > 0
        && (!IsPaused || !Parts.Any(row => row.HasTransfer && !row.HasKnownProgress));

    public bool ShowsBigPercent => TotalPartCount <= 1 && HasPercent;

    public string BatchPercentText => TotalPartCount > 1 && HasPercent ? $"{ProgressLabel} {ProgressText}" : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(CanCancel), nameof(ShowsProgress), nameof(ProgressOpacity), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel), nameof(ShowsProgress), nameof(ProgressOpacity), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsPaused { get; set; }

    /// <summary>
    /// 是否展示进度条与百分比：下载进行中、暂停或失败时；失败行保留进度快照，
    /// 用户才能判断「重试是否值得」（几乎下完与刚开始失败是完全不同的决策）.
    /// </summary>
    public bool ShowsProgress => IsRunning || IsPaused || HasFailed;

    /// <summary>
    /// 进度区透明度：暂停时进度条冻结，用降透明度让「已停下」在扫视列表时一眼可辨，
    /// 而不是只靠两个小字.
    /// </summary>
    public double ProgressOpacity => IsPaused && !IsRunning ? 0.65 : 1.0;

    public bool CanCancel => CanManageTask && (IsRunning || IsPaused || (CanRetry && !IsCanceled));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool IsCanceled { get; private set; }

    public bool CanRemove => !IsRunning && (IsComplete || CanManageTask);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool CanRetry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial bool IsComplete { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartSummaryText), nameof(HasPartSummary))]
    public partial int CompletedPartCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartSummaryText), nameof(HasPartSummary), nameof(ShowsBigPercent), nameof(ProgressLabel), nameof(BatchPercentText))]
    public partial int TotalPartCount { get; private set; }

    /// <summary>
    /// 多分P任务的整体进度摘要，例如「已完成 4/8 集」；无法统计时为空.
    /// </summary>
    public string PartSummaryText => TotalPartCount > 1
        ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadPartsCompletedSummary), CompletedPartCount, TotalPartCount)
        : string.Empty;

    public string ProgressLabel => ResourceToolkit.GetLocalizedString(
        TotalPartCount > 1 ? StringNames.DownloadBatchProgressLabel : StringNames.DownloadFileProgress);

    public bool HasPartSummary => PartSummaryText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProgress), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool HasFailed { get; private set; }

    /// <summary>
    /// 任务级失败的错误详情与建议；仅在失败后呈现，重试开始时清空.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailureDetail))]
    public partial string FailureDetail { get; private set; } = string.Empty;

    public bool HasFailureDetail => FailureDetail.Length > 0;

    [RelayCommand]
    internal Task RunAsync() => RunCoreAsync(allParts: true);

    private async Task RunCoreAsync(bool allParts)
    {
        if (IsRunning || _run is not { } run)
        {
            return;
        }

        if (!IsCurrentAccount)
        {
            this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueWrongAccount),
                Richasy.WinUIKernel.Share.Base.InfoType.Warning));
            return;
        }

        if (allParts)
        {
            PartControl?.Reset(resumeOnly: IsPaused);
            if (!IsPaused && QueueItem is { CanceledParts.Length: > 0 } item)
                QueueItem = item with { CanceledParts = [] };
        }
        _rerunParts = false;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var resuming = IsPaused;
        IsPaused = false;
        IsCanceled = false;
        _pauseRequested = false;
        CanRetry = false;
        HasFailed = false;
        FailureDetail = string.Empty;
        IsRunning = true;
        IsPreparing = true;
        Volatile.Write(ref _queuePosition, 0);
        if (!resuming)
        {
            Progress = 0;
        }
        Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
        var parts = new ConcurrentDictionary<int, DownloadPartProgress>();
        var rows = Parts.ToDictionary(row => row.Index);
        void PublishParts(bool updateStatus = true)
        {
            // 同一轮按 Index 只保留最后一次回报。计数与行更新使用同一份快照。
            var pageCount = 0;
            var removedCount = 0;
            foreach (var part in parts.Values.OrderBy(part => part.Index))
            {
                pageCount = Math.Max(pageCount, part.PageCount);
                var requestedStage = PartControl?.GetState(part.Index);
                if (requestedStage == DownloadPartStage.Removed || part.Stage == DownloadPartStage.Removed)
                {
                    removedCount++;
                    continue;
                }

                if (!rows.TryGetValue(part.Index, out var row))
                {
                    row = new DownloadPartRow(part.Index, part.Title, ChangePartState)
                    {
                        ResolveVideo = ResolvePartVideo,
                        DurationLabel = DownloadTransferText.FormatDuration(PartDurations.GetValueOrDefault(part.Index)),
                    };
                    rows.Add(part.Index, row);
                    Parts.Add(row);
                }

                var displayedPart = requestedStage is { } stage && stage != part.Stage
                    && part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing or DownloadPartStage.Failed)
                    ? part with
                    {
                        Stage = stage,
                        BytesPerSecond = 0,
                        Progress = stage == DownloadPartStage.Canceled ? null : part.Progress,
                        DownloadedBytes = stage == DownloadPartStage.Canceled ? null : part.DownloadedBytes,
                        TotalBytes = stage == DownloadPartStage.Canceled ? null : part.TotalBytes,
                    }
                    : part;
                row.Update(displayedPart);
            }

            _multiPartBatch |= pageCount > 1 || parts.Count > 1;
            TotalPartCount = DownloadBatchProgress.TotalParts(Parts.Count, pageCount, removedCount);
            CompletedPartCount = Parts.Count(row => row.IsSuccessful);
            var active = Parts.LastOrDefault(row => row.IsActive);
            RemainingText = updateStatus ? active?.RemainingText ?? string.Empty : string.Empty;
            SpeedText = updateStatus ? active?.SpeedText ?? string.Empty : string.Empty;
            if (updateStatus && active is not null)
            {
                TransferText = active.ScopeTransferText(TotalPartCount);
                Status = TotalPartCount > 1 && !active.HasTransfer
                    ? $"P{active.Index} · {active.StatusLabel}" : active.StatusLabel;
            }
            else if (updateStatus && Parts.Any(row => row.Stage == DownloadPartStage.Waiting))
            {
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
                TransferText = TotalPartCount == 1 && Parts.FirstOrDefault() is { Stage: DownloadPartStage.Waiting } waiting
                    ? waiting.ScopeTransferText(TotalPartCount) : string.Empty;
            }
            else if (updateStatus)
                TransferText = string.Empty;
        }
        var progress = new DownloadProgress();
        var progressTimer = this.Get<DispatcherQueue>().CreateTimer();
        progressTimer.Interval = TimeSpan.FromMilliseconds(125);
        progressTimer.Tick += (_, _) =>
        {
            PublishParts();
            var queuePosition = Volatile.Read(ref _queuePosition);
            if (queuePosition > 0 && Parts.Count == 0 && IsPreparing)
            {
                Status = string.Format(
                    ResourceToolkit.GetLocalizedString(StringNames.DownloadQueuedPosition), queuePosition);
            }
            else if (queuePosition == -1 && Parts.Count == 0 && IsPreparing)
            {
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadResolving);
            }

            var value = progress.Value;
            if (!double.IsNaN(value))
            {
                IsPreparing = false;
                var active = Parts.LastOrDefault(row => row.IsActive);
                if (TotalPartCount > 1)
                {
                    Progress = Math.Min(99, GetBatchProgress());
                    IsTransferIndeterminate = active?.IsIndeterminate == true;
                }
                else
                {
                    // 单分P任务：行首百分比与进度条必须采用和字节行相同的字节加权口径，
                    // 否则「89%」「37%」「进度条位置」三个数字同屏互斥，用户无法采信任何一个.
                    if (active is null && Parts.FirstOrDefault() is { Stage: DownloadPartStage.Waiting, ShowsProgress: true } waiting)
                    {
                        Progress = Math.Min(99, waiting.Progress);
                        IsTransferIndeterminate = false;
                    }
                    else if (active is { IsTransferring: true, IsIndeterminate: false })
                    {
                        Progress = Math.Min(99, active.Progress);
                        IsTransferIndeterminate = false;
                    }
                    else
                    {
                        Progress = Math.Min(99, value * 100);
                        IsTransferIndeterminate = IsRunning && active is not null;
                    }
                }
            }
        };
        progressTimer.Start();
        _changeActiveCount?.Invoke(1);

        try
        {
            var paths = await run(progress, part => parts[part.Index] = part, cancellation.Token);
            if (_rerunParts || PartControl?.HasPausedParts == true)
            {
                IsPaused = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.Paused);
                return;
            }
            paths = IncludeRestoredOutputs(paths, parts);
            if (paths.Count == 0)
            {
                if (!parts.IsEmpty && parts.Values.All(part => part.Stage is DownloadPartStage.Canceled or DownloadPartStage.Removed))
                {
                    FinishCancellation();
                    return;
                }
                CanRetry = true;
                // 字幕任务无产出时，准确说明两种可能（无字幕或仅有AI字幕被过滤），其余类型保持通用提示.
                Status = ResourceToolkit.GetLocalizedString(_downloadKind == DownloadKind.Subtitles
                    ? StringNames.DownloadSubtitleEmpty
                    : StringNames.DownloadNoOutput);
                this.Get<AppViewModel>().ShowTipCommand.Execute((Status, Richasy.WinUIKernel.Share.Base.InfoType.Warning));
                return;
            }

            if (parts.Values.Any(part => part.Stage == DownloadPartStage.Canceled))
            {
                CanRetry = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCanceled);
                return;
            }

            PublishParts(updateStatus: false);
            FinishDownload(paths);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (_pauseRequested)
            {
                IsPaused = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.Paused);
            }
            else
            {
                FinishCancellation();
            }
        }
        catch (Exception ex)
        {
            var flattened = ex is AggregateException { InnerException: { } cause } ? cause : ex;
            var detail = ErrorText.Describe(flattened);
            StringNames? advice = ErrorText.Classify(flattened) switch
            {
                ErrorText.FailureKind.NeedLogin => StringNames.DownloadFailNeedLogin,
                ErrorText.FailureKind.NeedVip => StringNames.DownloadFailNeedVip,
                ErrorText.FailureKind.RegionLocked => StringNames.DownloadFailRegionLocked,
                ErrorText.FailureKind.RateLimited => StringNames.DownloadFailRateLimited,
                ErrorText.FailureKind.NotFound => StringNames.DownloadFailNotFound,
                ErrorText.FailureKind.Network => StringNames.DownloadFailNetwork,
                ErrorText.FailureKind.Disk => StringNames.DownloadFailDisk,
                ErrorText.FailureKind.StaleResource => StringNames.DownloadFailStale,
                _ => null,
            };
            if (advice is { } adviceKey)
            {
                var adviceText = ResourceToolkit.GetLocalizedString(adviceKey);
                if (!detail.Contains(adviceText, StringComparison.Ordinal))
                    detail = $"{detail}。{adviceText}";
            }

            _logger.LogError("Download failed: {Detail}", detail);
            CanRetry = true;
            HasFailed = true;
            // 状态行保持简短可扫读，错误主因与建议独立成行红色呈现，
            // 避免多段文本挤在一行、用户无法判断该重试还是去检查磁盘.
            Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadFailed);
            FailureDetail = detail;
            this.Get<AppViewModel>().ShowTipCommand.Execute((
                string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadFailedTip), Title),
                Richasy.WinUIKernel.Share.Base.InfoType.Error));
        }
        finally
        {
            _changeActiveCount?.Invoke(-1);
            progressTimer.Stop();
            foreach (var part in parts.Values.Where(part => part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing or DownloadPartStage.Failed or DownloadPartStage.Canceled or DownloadPartStage.Paused or DownloadPartStage.Removed)))
            {
                if (PartControl?.GetState(part.Index) is DownloadPartStage.Canceled or DownloadPartStage.Removed)
                    continue;

                if (IsPaused)
                {
                    var snapshot = part.OnTaskPaused();
                    parts[part.Index] = snapshot;
                    if (snapshot.Stage == DownloadPartStage.Paused && cancellation.IsCancellationRequested)
                        PartControl?.SetState(part.Index, DownloadPartStage.Paused);
                    continue;
                }

                parts[part.Index] = part with
                {
                    Stage = cancellation.IsCancellationRequested ? DownloadPartStage.Canceled
                        : part.Stage == DownloadPartStage.Waiting ? DownloadPartStage.Skipped : DownloadPartStage.Failed,
                    Progress = null,
                    BytesPerSecond = 0,
                    DownloadedBytes = null,
                    TotalBytes = null,
                };
            }

            PublishParts(updateStatus: false);
            SaveStoppedParts();
            _cancellation = null;
            IsRunning = false;
            IsPreparing = false;
            IsTransferIndeterminate = false;
            if (IsPaused)
                RefreshStoppedBatch();
            else
                TransferText = string.Empty;

            if (_rerunParts && !cancellation.IsCancellationRequested)
                await RunCoreAsync(allParts: false);
            else if (IsCanceled && Parts.Count == 0 && parts.Values.Any(part => part.Stage == DownloadPartStage.Removed))
                _remove(this);
        }

    }

    private double GetBatchProgress() => DownloadBatchProgress.Calculate(
        CompletedPartCount, TotalPartCount, Parts.Where(row => !row.IsSuccessful).Select(row => row.ByteFraction));

    private void FinishDownload(IReadOnlyList<string> paths)
    {
        Complete(paths);
        this.Get<AppViewModel>().ShowTipCommand.Execute((
            string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadCompletedTip), Title),
            Richasy.WinUIKernel.Share.Base.InfoType.Success));
        _onCompleted(this);
        DeleteWorkspace();
    }

    private void RefreshStoppedBatch()
    {
        if (IsComplete)
            return;

        var state = DownloadBatchProgress.AfterStop(
            TotalPartCount, Parts.Count, CompletedPartCount,
            Parts.Any(row => row.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting),
            Parts.Any(row => row.Stage is DownloadPartStage.Failed or DownloadPartStage.Skipped));
        if (state == DownloadBatchProgress.StopState.Canceled)
        {
            if (CompletedPartCount > 0)
            {
                IsPaused = false;
                CanRetry = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCanceled);
            }
            else if (!IsCanceled)
                FinishCancellation();
            return;
        }

        if (state != DownloadBatchProgress.StopState.Paused)
        {
            IsPaused = false;
            IsCanceled = false;
            TransferText = SpeedText = string.Empty;
            if (state == DownloadBatchProgress.StopState.Completed)
            {
                // 整批路径校验失败时，只撤销无法独立确认产出的分P，清除旧的满额字节快照。
                var missing = ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing);
                var restored = QueueItem is { CompletedParts.Count: > 0 } item ? VerifyCompletedParts(item, ReadPartIndex?.Invoke()) : null;
                var paths = new List<string>();
                foreach (var row in Parts)
                {
                    if (PartControl?.GetStoppedOutputs(new[] { row.Index }) is { Length: > 0 } outputs)
                        paths.AddRange(outputs);
                    else if (restored?.GetValueOrDefault(row.Index) is { } saved)
                        paths.AddRange(saved.Paths);
                    else
                        row.Update(new(row.Index, row.Title, DownloadPartStage.Failed, Error: missing));
                }

                CompletedPartCount = Parts.Count(row => row.IsSuccessful);
                if (CompletedPartCount == Parts.Count && paths.Count > 0)
                {
                    FailureDetail = string.Empty;
                    HasFailed = CanRetry = false;
                    FinishDownload(paths);
                    return;
                }

                FailureDetail = missing;
                // 例如 200/201 集按整数显示时也不能舍入为 100%。
                Progress = Math.Min(99, GetBatchProgress());
            }
            else
            {
                Progress = GetBatchProgress();
            }

            HasFailed = CanRetry = true;
            Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadFailed);
            return;
        }

        var paused = Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Paused && row.HasTransfer);
        paused ??= Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Waiting && row.HasTransfer);
        paused ??= Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Paused);
        TransferText = paused?.ScopeTransferText(TotalPartCount) ?? string.Empty;
        var label = ResourceToolkit.GetLocalizedString(StringNames.Paused);
        Status = TotalPartCount > 1 && paused is { HasTransfer: false } ? $"P{paused.Index} · {label}" : label;
        Progress = TotalPartCount > 1 ? GetBatchProgress() : paused?.Progress ?? 0;
        OnPropertyChanged(nameof(BatchPercentText));
    }

    private Task ChangePartState(int index, DownloadPartStage? stage)
    {
        if (!CanManageTask)
            return Task.CompletedTask;

        PartControl?.SetState(index, stage);
        if (QueueItem is { } queued && stage != DownloadPartStage.Paused)
        {
            QueueItem = queued.WithPartState(index, stage);
            SaveQueue?.Invoke();
        }

        if (stage == DownloadPartStage.Removed)
        {
            if (Parts.FirstOrDefault(row => row.Index == index) is { } row)
                Parts.Remove(row);

            if (!IsRunning && Parts.Count == 0)
            {
                _remove(this);
                return Task.CompletedTask;
            }
        }

        // 取消或移除单集不能隐式启动已暂停的批次。
        if (!IsRunning && stage is DownloadPartStage.Canceled or DownloadPartStage.Removed)
        {
            if (stage == DownloadPartStage.Canceled)
                Parts.FirstOrDefault(row => row.Index == index)?.Cancel();
            else
                TotalPartCount = Math.Max(Parts.Count, TotalPartCount - 1);

            RefreshStoppedBatch();
            return Task.CompletedTask;
        }

        if (stage == DownloadPartStage.Paused)
            return Task.CompletedTask;

        if (IsRunning)
        {
            _rerunParts = true;
            return Task.CompletedTask;
        }

        return RunCoreAsync(allParts: false);
    }

    private sealed class DownloadProgress : IProgress<double>
    {
        private double _value = double.NaN;

        public double Value => Volatile.Read(ref _value);

        public void Report(double value) => Volatile.Write(ref _value, value);
    }

    /// <summary>
    /// 由下载引擎回调：排队位次（1 起），<c>null</c> 表示已拿到下载槽位.
    /// 在后台线程调用，这里只写 volatile 字段，由进度定时器在 UI 线程读取.
    /// </summary>
    internal void ReportQueuePosition(int? position)
        => Volatile.Write(ref _queuePosition, position ?? -1);

    private int _queuePosition;

    [RelayCommand]
    private void Cancel()
    {
        if (!CanManageTask)
            return;

        _pauseRequested = false;
        if (_cancellation is { } cancellation)
        {
            cancellation.Cancel();
        }
        else if (CanCancel)
        {
            FinishCancellation();
        }
    }

    private bool _pauseRequested;

    internal async Task PauseForExitAsync()
    {
        if (!IsRunning)
            return;

        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(IsRunning) && !IsRunning)
                stopped.TrySetResult();
        }

        PropertyChanged += OnStateChanged;
        try
        {
            RequestPause();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            PropertyChanged -= OnStateChanged;
        }
    }

    [RelayCommand]
    private void Pause()
    {
        if (CanManageTask)
            RequestPause();
    }

    private void RequestPause()
    {
        if (_cancellation is { IsCancellationRequested: false } cancellation)
        {
            _pauseRequested = true;
            cancellation.Cancel();
        }
    }

    private void FinishCancellation()
    {
        IsPaused = false;
        HasFailed = false;
        FailureDetail = string.Empty;
        TransferText = SpeedText = string.Empty;
        Progress = 0;
        IsCanceled = DeleteWorkspace();
        CanRetry = true;
        Status = ResourceToolkit.GetLocalizedString(IsCanceled ? StringNames.DownloadCanceled : StringNames.DownloadCleanupFailed);
        if (IsCanceled)
        {
            foreach (var part in Parts)
            {
                part.Cancel();
                if (part.CanRetry)
                    PartControl?.SetState(part.Index, DownloadPartStage.Canceled);
            }
        }
    }

    internal bool DeleteWorkspace()
    {
        try
        {
            if (WorkingDirectory is { } directory)
            {
                Directory.Delete(directory, recursive: true);
            }

            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "清理下载临时文件失败");
            return false;
        }
    }

    internal Func<Dictionary<string, DownloadPlaybackFile>?>? ReadPartIndex { get; set; }

    internal Action? SaveQueue { get; set; }

    private Dictionary<int, DownloadQueuePart> VerifyCompletedParts(DownloadQueueItem item, IReadOnlyDictionary<string, DownloadPlaybackFile>? index)
    {
        var verified = item.VerifiedParts(index);
        foreach (var number in item.CompletedParts.Keys)
        {
            // 传输其他分集时本地文件也可能被移走。清除跳过标记，允许后续单集重试。
            if (!verified.ContainsKey(number) && PartControl?.GetState(number) == DownloadPartStage.Existing)
                PartControl.SetState(number, null);
        }

        return verified;
    }

    internal void RestoreCompletedParts()
    {
        if (QueueItem is not { CompletedParts.Count: > 0 } item || PartControl is not { } control)
            return;

        var verified = VerifyCompletedParts(item, ReadPartIndex?.Invoke());
        foreach (var number in verified.Keys)
        {
            // 同一进程继续使用引擎按 CID 匹配的缓存。重启后的控制器没有该缓存。
            if (control.GetStoppedOutputs(new[] { number }).Length == 0)
                control.SetState(number, DownloadPartStage.Existing);
        }

        QueueItem = item with { CompletedParts = verified };
    }

    private void SaveStoppedParts()
    {
        // 引擎停止后才可读取完整产物，整批暂停时 DownloadAsync 不返回路径。
        if (QueueItem is not { } item || IsCanceled || PartControl is not { } control
            || !Parts.Any(row => row.IsSuccessful) || ReadPartIndex?.Invoke() is not { } index)
            return;

        var completed = VerifyCompletedParts(item, index);
        foreach (var row in Parts.Where(row => row.IsSuccessful))
        {
            if (item.RemovedParts.Contains(row.Index) || item.CanceledParts.Contains(row.Index)
                || control.GetStoppedOutputs(new[] { row.Index }) is not { Length: > 0 } paths
                || !index.TryGetValue(paths[0], out var owner))
                continue;

            var part = new DownloadQueuePart(owner.VideoId, owner.PartId, paths);
            if (!part.IsVerified(item, index))
                continue;

            try
            {
                if (item.Kind != DownloadKind.Video || control.GetCompletedVideo(row.Index)?.Cid == part.Cid)
                    completed[row.Index] = part;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _logger.LogWarning(ex, "检查已完成分集 {Part} 失败", row.Index);
            }
        }

        QueueItem = item with { CompletedParts = completed };
        SaveQueue?.Invoke();
    }

    private (string Cid, string Path)? GetCompletedVideo(int number)
    {
        if (PartControl?.GetCompletedVideo(number) is { } current)
            return current;

        if (PartControl?.GetState(number) == DownloadPartStage.Existing
            && QueueItem?.CompletedParts.GetValueOrDefault(number) is { } part
            && part.Paths.FirstOrDefault(DownloadQueuePart.IsVideo) is { } video && File.Exists(video))
            return (part.Cid, video);

        return null;
    }

    private IReadOnlyList<string> IncludeRestoredOutputs(IReadOnlyList<string> paths, IDictionary<int, DownloadPartProgress> parts)
    {
        if (QueueItem is not { CompletedParts.Count: > 0 } item)
            return paths;

        // SetState(Existing) 只令引擎跳过该分集，返回的路径中不含这部分产物。
        var restored = parts.Values.Where(part => PartControl?.GetState(part.Index) == DownloadPartStage.Existing).ToArray();
        if (restored.Length == 0)
            return paths;

        var verified = VerifyCompletedParts(item, ReadPartIndex?.Invoke());
        var merged = new List<string>(paths);
        foreach (var row in restored)
        {
            if (!verified.TryGetValue(row.Index, out var part))
            {
                var error = ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing);
                parts[row.Index] = row with { Stage = DownloadPartStage.Failed, Error = error, Progress = null };
                throw new FileNotFoundException(error);
            }

            merged.AddRange(part.Paths);
        }

        return merged;
    }
}
