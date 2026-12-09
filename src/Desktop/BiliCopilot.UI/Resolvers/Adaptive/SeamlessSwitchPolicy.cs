// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.Resolvers;

internal enum SeamlessSwitchAction
{
    Ignore,
    Commit,
    Defer,
    Reload,
    RetryVideo,
}

/// <summary>
/// 无感切换结果的应用层处置：不接触调度器、原生播放器与网络，
/// 只把内核给出的状态/原因映射为「提交/忽略/稍后重试/补一次视频切换/降级重载」。
/// </summary>
internal static class SeamlessSwitchPolicy
{
    /// <summary>只有仍在播放且媒体在中转通道内、目标完整描述时才值得尝试无缝切换。</summary>
    public static bool CanAttempt(bool onDemand, bool initialized, bool playing, bool paused, bool relayed, bool described)
        => onDemand && initialized && playing && !paused && relayed && described;

    /// <summary>升档失败不值得打断播放：静默升档失败留在原档，交给重试冷却；降档失败必须重载。</summary>
    public static bool ShouldDeferUpgrade(MpvSeamlessSwitchResult result, SeamlessSwitchAction action,
        bool silent, bool video, int fromQuality, int toQuality)
        => action == SeamlessSwitchAction.Reload && result.Status == MpvSeamlessSwitchStatus.Failed
            && silent && video && toQuality > fromQuality;

    public static SeamlessSwitchAction Decide(MpvSeamlessSwitchResult result, bool video, int retries,
        bool latest, bool sameFile, bool stablePlayback)
    {
        if (!latest || !sameFile)
        {
            return SeamlessSwitchAction.Ignore;
        }

        if (result.Status == MpvSeamlessSwitchStatus.Switched)
        {
            return SeamlessSwitchAction.Commit;
        }

        if (result.Status == MpvSeamlessSwitchStatus.NotSupported)
        {
            return result.Reason == MpvSeamlessSwitchReason.Paused ? SeamlessSwitchAction.Defer : SeamlessSwitchAction.Reload;
        }

        if (result.Status == MpvSeamlessSwitchStatus.Cancelled)
        {
            return result.Reason is MpvSeamlessSwitchReason.Superseded or MpvSeamlessSwitchReason.CallerCancelled or MpvSeamlessSwitchReason.Disposed
                ? SeamlessSwitchAction.Ignore : SeamlessSwitchAction.Defer;
        }

        return video && result.Reason == MpvSeamlessSwitchReason.MissedBoundary && retries == 0 && stablePlayback
            ? SeamlessSwitchAction.RetryVideo : SeamlessSwitchAction.Reload;
    }
}

/// <summary>音/视频共用一条最新意图序列：过期的请求结果一律忽略。</summary>
internal sealed class SeamlessRequestSequence
{
    private long _latest;

    public long Next() => ++_latest;

    public bool IsLatest(long request) => request == _latest;
}
