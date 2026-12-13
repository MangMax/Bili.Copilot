// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    /// <summary>
    /// 取消未决的长暂停断流计时（#226）；实现见 WinUI 分部文件，测试工程链接本文件即可编译。
    /// </summary>
    partial void CancelLongPauseSever();

    /// <summary>
    /// 重置长暂停断流状态（计时器、待恢复位置、断流标记）（#226）。
    /// </summary>
    partial void ResetLongPauseSever();

    /// <summary>
    /// loadfile 恢复期间抑制断流计时；测试工程用空实现替身。
    /// </summary>
    partial void SuppressLongPauseSever();

    /// <summary>
    /// 解除断流抑制；测试工程用空实现替身。
    /// </summary>
    partial void UnsuppressLongPauseSever();

    /// <summary>
    /// 取消进行中的自动换节点/重签操作（#263）；生产实现在 PlayerViewModel.Network.cs，
    /// 测试工程无实现时调用被编译器省略。
    /// </summary>
    partial void CancelNetworkFailover();

    partial void ResetVideoTasks();

    /// <summary>
    /// 让视图模型立即失效：关闭、释放与初始化失败回滚都从这里开始。
    /// 只做幂等的状态失效，重复调用安全。
    /// </summary>
    internal void InvalidateForRelease()
    {
        // 先拒绝迟到回调，再取消弹幕加载；之后的回调都会被 CapturePlaybackValidity 拦下。
        _isDanmakuClosed = true;
        ResetVideoTasks();
        CancelPlaybackRefresh();
        CancelNetworkFailover();
        StopLiveRecoveryMonitor();
        ResetLongPauseSever();
        _danmakuLoadSession?.Dispose();
        // 关闭窗口时取消仍在进行的直播地址请求与房间详情请求。
        if (_sourceResolver is LiveMediaSourceResolver liveResolver)
        {
            liveResolver.Cancel();
        }

        if (Connector is LiveConnectorViewModel liveConnector)
        {
            liveConnector.CancelPending();
        }
    }

    /// <summary>
    /// 当前会话是否仍然有效；用于点击等不需要“先捕获、await 后复查”的同步入口。
    /// </summary>
    /// <returns>会话仍是当前会话时为 true。</returns>
    internal bool IsSessionCurrent() => CapturePlaybackValidity()();

    /// <summary>
    /// 释放路径：先失效视图模型，再等已接纳的写入落定，最后释放原生资源。
    /// 释放闸门保证它只会执行一次，但失效本身是幂等的。
    /// </summary>
    /// <param name="releaseResources">释放会话创建的原生资源。</param>
    /// <returns><see cref="Task"/>。</returns>
    internal async Task ReleaseSessionCoreAsync(Func<Task> releaseResources)
    {
        ArgumentNullException.ThrowIfNull(releaseResources);
        InvalidateForRelease();
        // 释放前等已接纳的调速与跳转落定，避免它们打到已销毁的客户端。
#pragma warning disable VSTHRD003
        await WaitForSpeedChangesAsync();
        await WaitForPositionChangesAsync();
        // 死核心重建可能正在 teardown 同一批 player/client 句柄：等它落停再做最终释放。
        await _coreRebuild.Drained;
#pragma warning restore VSTHRD003
        await releaseResources();
    }
}
