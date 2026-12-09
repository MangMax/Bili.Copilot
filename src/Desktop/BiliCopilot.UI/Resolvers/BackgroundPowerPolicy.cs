// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Resolvers;

/// <summary>
/// 后台效率模式的触发条件策略：纯逻辑，供单元测试.
/// </summary>
internal static class BackgroundPowerPolicy
{
    /// <summary>
    /// 仅当应用完全退到后台（窗口不可见或最小化）且没有任何活动播放时才进入效率模式；
    /// 恢复前台或开始播放（含后台听视频）立即退出.
    /// </summary>
    /// <param name="isWindowVisible">主窗口是否处于可见且未最小化状态.</param>
    /// <param name="hasActivePlayback">是否有播放器处于连接/缓冲/寻位/播放中.</param>
    internal static bool ShouldUseEfficiencyMode(bool isWindowVisible, bool hasActivePlayback)
        => !isWindowVisible && !hasActivePlayback;
}
