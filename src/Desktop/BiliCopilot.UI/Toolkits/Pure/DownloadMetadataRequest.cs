// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

// 历史记录跨会话共享。只记住请求所属的会话，不延长其生命周期。
internal sealed class DownloadMetadataRequest(object session)
{
    private readonly WeakReference<object> _owner = new(session);

    internal bool BelongsTo(object? current)
        => _owner.TryGetTarget(out var owner) && ReferenceEquals(owner, current);

    internal bool CanApply(object? current, DownloadMetadataRequest? latest)
        => ReferenceEquals(this, latest) && BelongsTo(current);
}
