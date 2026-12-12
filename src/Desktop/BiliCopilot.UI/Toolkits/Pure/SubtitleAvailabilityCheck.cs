// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 字幕下载预检的纯逻辑：根据字幕元数据与用户的 AI 字幕过滤设置，推断本次下载可能的产出.
/// </summary>
internal static class SubtitleAvailabilityCheck
{
    /// <summary>
    /// 预检结论.
    /// </summary>
    internal enum Result
    {
        /// <summary>有可下载的字幕，直接走正常下载.</summary>
        Available,

        /// <summary>视频没有任何字幕，无需发起下载.</summary>
        NoSubtitles,

        /// <summary>视频只有 AI 字幕且当前设置为跳过，按现状下载必然无产出.</summary>
        OnlyAiFiltered,

        /// <summary>预检信息不足（缺少分P信息或接口失败），不做判断，按正常流程下载.</summary>
        Unknown,
    }

    /// <summary>
    /// 判定单条字幕元数据是否为 AI 字幕.
    /// </summary>
    /// <remarks>
    /// AI 字幕的内容地址位于 /bfs/ai_subtitle/ 路径下（内核据此置 IsAI），
    /// 显示名称通常带「AI」字样；两者任一命中即视为 AI 字幕.
    /// </remarks>
    internal static bool IsAiSubtitle(string languageName, string url, bool kernelFlag)
        => kernelFlag
            || url.Contains("/bfs/ai_subtitle/", StringComparison.OrdinalIgnoreCase)
            || languageName.Contains("AI", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 评估下载结果.
    /// </summary>
    /// <param name="metas">字幕元数据（语言名、地址、内核 AI 标记）；<c>null</c> 表示预检失败.</param>
    /// <param name="skipAi">用户是否设置了跳过 AI 字幕.</param>
    internal static Result Evaluate(IReadOnlyList<(string LanguageName, string Url, bool IsAI)>? metas, bool skipAi)
    {
        if (metas is null)
        {
            return Result.Unknown;
        }

        if (metas.Count == 0)
        {
            return Result.NoSubtitles;
        }

        var hasHuman = metas.Any(meta => !IsAiSubtitle(meta.LanguageName, meta.Url, meta.IsAI));
        return hasHuman || !skipAi ? Result.Available : Result.OnlyAiFiltered;
    }
}