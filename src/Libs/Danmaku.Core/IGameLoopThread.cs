// Copyright (c) Richasy. All rights reserved.

namespace Richasy.Danmaku;

/// <summary>
/// 游戏循环线程接口.
/// </summary>
internal interface IGameLoopThread : IDisposable
{
    /// <summary>
    /// 启动调度器.
    /// </summary>
    void StartDispatcher();

    /// <summary>
    /// 停止调度器.
    /// </summary>
    void StopDispatcher();

    /// <summary>
    /// 在游戏循环线程上异步运行处理器.
    /// </summary>
    Task RunAsync(Action action);

    /// <summary>
    /// 检查当前线程是否有游戏循环线程访问权限.
    /// </summary>
    bool HasThreadAccess();
}
