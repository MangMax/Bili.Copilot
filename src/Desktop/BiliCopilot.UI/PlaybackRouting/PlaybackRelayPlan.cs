// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.MpvKernel.Relay;

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// 一条流（视频或音频）交给中转层的完整描述：有序候选、起始索引与码率。
/// 候选的顺序来自 <see cref="PlaybackRouteSelector.SelectOrdered"/>，与手动选择的第一候选一致。
/// 签名 URL 只在内存中传递，永不落盘也永不入日志。
/// </summary>
internal sealed class RelayStreamPlan
{
    public required IReadOnlyList<StreamCandidate> Candidates { get; init; }

    /// <summary>当前候选下标。中转层自行轮换或应用层换节点后同步更新。</summary>
    public int CurrentIndex { get; set; }

    /// <summary>码率（bps），用于估算播放消耗的下载速率；未知为 0。</summary>
    public int Bandwidth { get; init; }

    /// <summary>签名地址的到期时刻（deadline 参数）；未知为 null。</summary>
    public DateTimeOffset? Deadline { get; init; }

    public StreamCandidate? Current =>
        Candidates.Count > 0 && CurrentIndex >= 0 && CurrentIndex < Candidates.Count
            ? Candidates[CurrentIndex]
            : null;

    /// <summary>当前下标之后尚未尝试的候选数。</summary>
    public int Remaining => Math.Max(0, Candidates.Count - CurrentIndex - 1);

    /// <summary>把当前下标移动到下一个未尝试的候选；没有则返回 null。</summary>
    public StreamCandidate? MoveToNext()
    {
        if (Remaining <= 0)
        {
            return null;
        }

        CurrentIndex++;
        return Current;
    }

    public IReadOnlyList<RelayUpstream> ToUpstreams()
        => Candidates.Select(candidate => new RelayUpstream(candidate.Url, candidate.Category)).ToArray();
}

/// <summary>
/// 一次取源产出的中转计划：视频/音频两条流的候选表与共享的上游请求头。
/// 请求头（Referer/Cookie/User-Agent）由中转层在上游请求注入，mpv 侧不再携带。
/// </summary>
internal sealed class RelayMediaPlan
{
    public RelayStreamPlan? Video { get; init; }

    public RelayStreamPlan? Audio { get; init; }

    /// <summary>音频轨是否作为主文件加载（无独立视频流时）。</summary>
    public bool AudioIsMain { get; init; }

    public required IReadOnlyDictionary<string, string> Headers { get; init; }

    public int Quality { get; init; }

    /// <summary>两条流中最早的签名到期时刻；任一流未知时为 null。</summary>
    public DateTimeOffset? Deadline =>
        Video?.Deadline is { } video && Audio?.Deadline is { } audio
            ? video < audio ? video : audio
            : Video?.Deadline ?? Audio?.Deadline;

    public RelayStreamPlan? Stream(PlaybackStreamKind kind)
        => kind == PlaybackStreamKind.Video ? Video : Audio;

    public bool HasStream(PlaybackStreamKind kind)
        => kind == PlaybackStreamKind.Video ? Video is not null || AudioIsMain : Audio is not null;
}
