// Copyright (c) Richasy. All rights reserved.

namespace Richasy.Danmaku;

/// <summary>
/// 游戏循环线程客户端接口.
/// </summary>
internal interface IGameLoopClient
{
    /// <summary>
    /// 游戏循环启动时调用.
    /// </summary>
    void OnGameLoopStarting();

    /// <summary>
    /// 游戏循环停止时调用.
    /// </summary>
    void OnGameLoopStopped();
}
