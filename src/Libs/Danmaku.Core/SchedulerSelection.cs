// Copyright (c) Richasy. All rights reserved.

using System.Collections.Generic;
using Richasy.Danmaku.Models;

namespace Richasy.Danmaku;

internal sealed class SchedulerSelection
{
    internal readonly SchedulerWork Work;

    internal readonly IReadOnlyList<DanmakuItem> Items;

    internal readonly int Cursor;

    internal SchedulerSelection(SchedulerWork work, List<DanmakuItem> items, int cursor)
    {
        Work = work;
        Items = items.AsReadOnly();
        Cursor = cursor;
    }
}
