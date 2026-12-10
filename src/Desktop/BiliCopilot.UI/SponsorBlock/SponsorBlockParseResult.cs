// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手接口解析结果：区分「节点明确无数据」与「节点返回坏数据」，
/// 前者是成功应答，后者是节点故障、应触发切换（#279）.
/// </summary>
public readonly struct SponsorBlockParseResult
{
    private SponsorBlockParseResult(IReadOnlyList<SponsorBlockSegment> segments, bool isCorrupt)
    {
        Segments = segments;
        IsCorrupt = isCorrupt;
    }

    /// <summary>按开始时间排序的有效可处理片段；<see cref="IsCorrupt"/> 为真时为空.</summary>
    public IReadOnlyList<SponsorBlockSegment> Segments { get; }

    /// <summary>节点返回了无法解析的坏数据（如 200+畸形 JSON）；与「该视频无片段」是两回事.</summary>
    public bool IsCorrupt { get; }

    public static SponsorBlockParseResult Success(IReadOnlyList<SponsorBlockSegment> segments)
        => new(segments, false);

    public static SponsorBlockParseResult Corrupt()
        => new(Array.Empty<SponsorBlockSegment>(), true);
}
