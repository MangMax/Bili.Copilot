// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;

namespace BiliCopilot.UI.AI.Chat;

/// <summary>本次对话已确认的目标与输出方式。快照中不存放凭据。</summary>
internal sealed record AIChatConfigSnapshot(VideoTaskRoute Route, bool UseStreaming)
{
    public string Provider => Route.Name;

    public string ModelId => Route.ModelId;
}
