// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 等待数据和视口就绪后定位一次，后续布局变化不打断用户手动滚动.
/// </summary>
internal sealed class PlaybackScrollRequest<T>(Predicate<T> isCurrent)
{
    internal bool IsPending { get; private set; }

    internal void Request() => IsPending = true;

    internal void Cancel() => IsPending = false;

    internal int TakeIndex(IReadOnlyList<T>? displayedItems, bool hasViewport)
    {
        if (!IsPending || !hasViewport || displayedItems is not { Count: > 0 })
        {
            return -1;
        }

        IsPending = false;
        for (var i = 0; i < displayedItems.Count; i++)
        {
            if (isCurrent(displayedItems[i]))
            {
                return i;
            }
        }

        // 花絮等分组可能不包含当前播放项，保持用户的位置.
        return -1;
    }
}
