// Copyright (c) Richasy. All rights reserved.

using System;
using Richasy.Danmaku.Models;

namespace Richasy.Danmaku;

internal interface ICoreExecutionSurface
{
    void Add(uint layer, DanmakuItem item);

    void AddCaptured(uint layer, DanmakuItem preparation, DanmakuItem live);

    void Configure(DanmakuConfiguration config);

    void SetPlayback(bool playing);

    void SetTime(TimeSpan step, TimeSpan total);

    void BeginRebuild(uint target, TimeSpan total);

    void AdvanceRebuild(TimeSpan step, TimeSpan total);

    void EndRebuild();
}
