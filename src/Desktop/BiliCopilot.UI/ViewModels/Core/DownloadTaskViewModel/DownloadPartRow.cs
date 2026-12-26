// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Humanizer;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class DownloadPartRow(int index, string title, Func<int, DownloadPartStage?, Task> changeState) : ObservableObject
{
    private DownloadPartProgress? _part;
    private DownloadPlaybackFile? _video;

    internal Func<int, (DownloadPlaybackFile? Video, string? Issue)>? ResolveVideo { get; init; }

    [ObservableProperty]
    public partial bool CanPlayLocal { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlaybackIssue))]
    public partial string? PlaybackIssue { get; private set; }

    public bool HasPlaybackIssue => PlaybackIssue is not null;

    internal void RefreshLocalVideo()
    {
        (_video, PlaybackIssue) = IsSuccessful && ResolveVideo is { } resolve ? resolve(Index) : default;
        CanPlayLocal = _video is not null;
    }

    [RelayCommand]
    private async Task PlayLocalAsync()
    {
        var expected = _video;
        RefreshLocalVideo();
        if (_video is not { } file || file != expected)
        {
            this.Get<AppViewModel>().ShowTipCommand.Execute((PlaybackIssue ?? ResourceToolkit.GetLocalizedString(StringNames.DownloadPartIndexUnavailable), Richasy.WinUIKernel.Share.Base.InfoType.Warning));
            return;
        }

        await this.Get<AppViewModel>().OpenPlayerCommand.ExecuteAsync(new MediaSnapshot(file.Path, Title));
    }

    internal string DurationLabel { get; init; } = string.Empty;

    [ObservableProperty]
    public partial string CompletedInfo { get; private set; } = string.Empty;

    public int Index { get; } = index;

    public string Title { get; } = title.StartsWith($"P{index} ", StringComparison.OrdinalIgnoreCase)
        ? title : $"P{index} · {title}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsSuccessful), nameof(IsInterrupted), nameof(IsFailed), nameof(ShowsProgress))]
    public partial DownloadPartStage Stage { get; private set; }

    /// <summary>
    /// 等待和暂停时只展示有确定进度的轨道.
    /// </summary>
    public bool ShowsProgress => IsActive || (Stage is DownloadPartStage.Waiting or DownloadPartStage.Paused && Progress > 0);

    public bool IsActive => Stage is DownloadPartStage.Resolving or DownloadPartStage.Extras or DownloadPartStage.Video
        or DownloadPartStage.Audio or DownloadPartStage.Muxing or DownloadPartStage.Retrying;

    /// <summary>
    /// 是否正在传输字节（视频/音频轨道）：只有这个阶段的分P进度才是字节口径，
    /// 才能用于驱动任务级进度条；解析/混流等阶段没有可信的字节进度.
    /// </summary>
    public bool IsTransferring => Stage is DownloadPartStage.Video or DownloadPartStage.Audio;

    /// <summary>
    /// 当前分P已传字节占其总量的比例（0-1），优先用精确字节数推算。
    /// 与量化到整数的 <see cref="Progress"/> 不同，这个值在暂停后重新解析、
    /// 引擎清空百分比时仍然有效，任务级批次进度用它才能不在恢复瞬间回退.
    /// </summary>
    internal double ByteFraction { get; private set; }

    internal bool HasKnownProgress => _part is { Progress: not null } or { DownloadedBytes: not null, TotalBytes: > 0 };

    public bool IsSuccessful => Stage is DownloadPartStage.Completed or DownloadPartStage.Existing;

    public bool IsInterrupted => Stage is DownloadPartStage.Paused or DownloadPartStage.Canceled;

    public bool IsFailed => Stage == DownloadPartStage.Failed;

    [ObservableProperty]
    public partial string StatusLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProgress))]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    internal string RemainingText { get; private set; } = string.Empty;

    private string ProgressPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 任务级聚合视图使用的传输文本：不含百分比，避免与行首大号百分比重复.
    /// </summary>
    private string AggregateTransferText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SpeedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanPause { get; set; }

    [ObservableProperty]
    public partial bool CanContinue { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemovePart))]
    public partial bool CanRetry { get; set; }

    /// <summary>
    /// 是否可从列表移除该分P：与可重试的终态范围一致.
    /// </summary>
    public bool CanRemovePart => CanRetry;

    /// <summary>
    /// 失败分P的错误摘要，供行内直接展示；无错误时为空.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorDetail { get; set; } = string.Empty;

    public bool HasError => ErrorDetail.Length > 0;

    [RelayCommand]
    private Task PauseAsync() => ChangeStateAsync(DownloadPartStage.Paused);

    [RelayCommand]
    private Task ContinueAsync() => ChangeStateAsync(null);

    [RelayCommand]
    private Task CancelAsync() => ChangeStateAsync(DownloadPartStage.Canceled);

    [RelayCommand]
    private Task RetryAsync() => ChangeStateAsync(null);

    [RelayCommand]
    private Task RemoveAsync() => ChangeStateAsync(DownloadPartStage.Removed);

    private async Task ChangeStateAsync(DownloadPartStage? stage)
    {
        CanPause = CanContinue = CanCancel = CanRetry = false;
        await changeState(Index, stage);
    }

    internal void Update(DownloadPartProgress part)
    {
        if (ReferenceEquals(_part, part))
        {
            return;
        }

        if (part.Stage == DownloadPartStage.Paused && part.DownloadedBytes is null
            && _part is { Stage: DownloadPartStage.Paused } previous)
            part = previous;

        if (part.Stage == DownloadPartStage.Waiting)
        {
            var checkpoint = _part is { Stage: DownloadPartStage.Paused or DownloadPartStage.Waiting } ? _part : null;
            var waiting = DownloadTransferText.WaitingProgress(
                part.DownloadedBytes, part.TotalBytes, checkpoint?.DownloadedBytes, checkpoint?.TotalBytes);
            part = part with { DownloadedBytes = waiting.Received, TotalBytes = waiting.Total, Progress = waiting.Fraction };
        }

        _part = part;
        var status = part.Stage switch
        {
            DownloadPartStage.Resolving => StringNames.DownloadResolving,
            DownloadPartStage.Extras => StringNames.DownloadExtras,
            DownloadPartStage.Video => StringNames.DownloadVideoTrack,
            DownloadPartStage.Audio => StringNames.DownloadAudioTrack,
            DownloadPartStage.Muxing => StringNames.DownloadMuxing,
            DownloadPartStage.Retrying => StringNames.DownloadRetryingPart,
            DownloadPartStage.Completed or DownloadPartStage.Existing => StringNames.DownloadCompleted,
            DownloadPartStage.Failed => StringNames.DownloadFailed,
            DownloadPartStage.Canceled => StringNames.DownloadCanceled,
            DownloadPartStage.Paused => StringNames.Paused,
            DownloadPartStage.Skipped => StringNames.DownloadSkippedPart,
            _ => StringNames.DownloadWaiting,
        };
        var text = ResourceToolkit.GetLocalizedString(status);
        Stage = part.Stage;
        RefreshLocalVideo();
        CompletedInfo = IsSuccessful
            ? part.DownloadedBytes is > 0 ? part.DownloadedBytes.Value.FormatByteSize() : DurationLabel
            : string.Empty;
        StatusLabel = text;
        Status = string.IsNullOrEmpty(part.Error) ? text : $"{text} · {part.Error}";
        // 进度条只在传输轨道（视频/音频）携带可信字节进度时才走确定模式；
        // 解析、混流等阶段没有进度语义，一律转不定动画，避免用上一轮的
        // 残留字节画出一条「假 45%」的实心进度条.
        var isTransferStage = part.Stage is DownloadPartStage.Video or DownloadPartStage.Audio;
        ByteFraction = part is { DownloadedBytes: { } receivedBytes, TotalBytes: { } totalBytes } && totalBytes > 0
            ? Math.Clamp((double)receivedBytes / totalBytes, 0, 1)
            : Math.Clamp(part.Progress ?? 0, 0, 1);
        IsIndeterminate = IsActive && (!isTransferStage || !HasKnownProgress);
        Progress = isTransferStage || part.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting ? ByteFraction * 100 : 0;
        // 暂停按钮只对真正在传输/解析的活动分P有意义；等待中的分P还没开始，
        // 对它只能取消（踢出队列），挂一个暂停图标会让用户以为有东西正在流动.
        CanPause = IsActive;
        CanContinue = part.Stage == DownloadPartStage.Paused;
        CanCancel = IsActive || part.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting;
        CanRetry = part.Stage is DownloadPartStage.Canceled or DownloadPartStage.Failed or DownloadPartStage.Skipped;
        ErrorDetail = part.Stage is DownloadPartStage.Failed or DownloadPartStage.Skipped
            ? DownloadErrorDetail.Format(part.Error, ResourceToolkit.GetLocalizedString(StringNames.DownloadFailDisk))
            : string.Empty;
        SpeedText = isTransferStage && part.BytesPerSecond > 0 ? $"{((long)part.BytesPerSecond).FormatByteSize()}/s" : string.Empty;
        if ((!isTransferStage && !CanContinue && part.Stage != DownloadPartStage.Waiting) || part.DownloadedBytes is not { } received)
        {
            RemainingText = ProgressPrefix = TransferText = AggregateTransferText = string.Empty;
            return;
        }

        var bytes = received.FormatByteSize();
        var total = part.TotalBytes?.FormatByteSize();
        var fraction = part.TotalBytes is > 0 ? ByteFraction : part.Progress;
        RemainingText = isTransferStage ? FormatTimeRemaining(part) : string.Empty;
        var remaining = RemainingText.Length > 0 ? $" · {RemainingText}" : string.Empty;
        ProgressPrefix = DownloadTransferText.FormatProgressPrefix(bytes, total, fraction);
        TransferText = ProgressPrefix + remaining;
        AggregateTransferText = DownloadTransferText.FormatProgressPrefix(bytes, total, fraction, includePercent: false);
    }

    internal string ScopeTransferText(int pageCount)
    {
        if (pageCount <= 1 || !HasTransfer)
            return AggregateTransferText;

        return $"P{Index} · {ProgressPrefix}";
    }

    internal static string FormatTimeRemaining(DownloadPartProgress part)
    {
        if (part is not { BytesPerSecond: > 0, TotalBytes: { } total, DownloadedBytes: { } received }
            || total <= received)
        {
            return string.Empty;
        }

        var seconds = Math.Max(1.0, Math.Ceiling((total - received) / part.BytesPerSecond));
        var remaining = TimeSpan.FromSeconds(seconds).Humanize(precision: 1);
        return string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadTimeRemaining), remaining);
    }

    internal void Cancel()
    {
        if (_part is { } part && part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing))
        {
            Update(part with { Stage = DownloadPartStage.Canceled, Progress = null, DownloadedBytes = null, TotalBytes = null, BytesPerSecond = 0 });
        }
    }
}
