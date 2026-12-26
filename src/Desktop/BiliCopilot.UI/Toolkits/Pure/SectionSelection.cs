// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal enum SectionListState
{
    Unavailable,
    Partial,
    Complete,
}

internal static class SectionSelection
{
    // 只有完整列表才能确认原目标已消失。临时回落到首项时保留偏好，方便后续分页或重试恢复。
    internal static (T? Section, string? ReplacementId) Restore<T>(
        IReadOnlyList<T> sections, string preferredId, Func<T, string> getId, SectionListState state)
        where T : class
    {
        if (sections.Count == 0)
            return (null, null);

        var match = sections.FirstOrDefault(section => getId(section) == preferredId);
        return match is not null
            ? (match, null)
            : (sections[0], state == SectionListState.Complete ? getId(sections[0]) : null);
    }
}
