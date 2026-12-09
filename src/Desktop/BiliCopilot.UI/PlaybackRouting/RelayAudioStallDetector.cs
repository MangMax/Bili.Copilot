// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// 独立音轨中转流的停滞判定，纯逻辑无状态，可直接单元测试。
/// </summary>
/// <remarks>
/// 中转是需求驱动：没有后台预读，mpv 不读就没有上游流量，因此「接收静默」本身歧义——
/// 可能是上游死了，也可能是 mpv 没在索取。分流器是播放位置：
/// 推进中的播放必然在实时消耗音轨，此时静默就是上游死亡的证据；
/// 而冻结分两种——预读填满的冻结有缓存可消费、恢复播放即解，无需换节点；
/// 音轨饿死导致的冻结只有换节点能解。区分这两种冻结的恰恰是接收静默本身：
/// 健康节点在饿死型冻结前必然已停止送达（否则不会饿死），
/// 填充型冻结的上游则是活的、恢复索取后秒级恢复送达。
/// 因此对两种形态同一判定：未完整送达 + 接收静默持续超时即停滞。
/// 这同时消除了旧实现「以位置推进为前提」的死锁——音轨断流冻结位置后永远无法满足前提。
/// </remarks>
internal static class RelayAudioStallDetector
{
    /// <summary>
    /// 上游一个字节都没收到的静默持续这么久，音轨即判定停滞。
    /// 取值大于单次 CDN 连接重建的典型耗时，小于用户对音画冻结的容忍。
    /// </summary>
    public static readonly TimeSpan SilenceTimeout = TimeSpan.FromSeconds(6);

    /// <summary>
    /// 音频中转流是否处于「应然消费却长期静默」的停滞状态。
    /// </summary>
    /// <param name="userPaused">用户已暂停：不消费是用户的选择，不是节点的错。</param>
    /// <param name="seeking">seek 进行中：缓存清空的重新填充不算停滞。</param>
    /// <param name="position">播放位置（秒）：起播前的静默由起播超时链路负责。</param>
    /// <param name="duration">媒体时长（秒）：接近文件尾时音轨可能先播完，不做判定；0 表示未知。</param>
    /// <param name="length">音轨文件全长（字节）：为 null 表示未知，此时不做判定。</param>
    /// <param name="forwardBytes">已送达的最大字节偏移：达到全长即完整送达，之后静默是正常的。</param>
    /// <param name="bytesPerSecond">上游接收速率：窗口内有字节到达即非静默。</param>
    /// <param name="secondsSinceLastReceived">距上游最后一次送达字节的秒数；null 表示从未收到。</param>
    public static bool IsStalled(
        bool userPaused,
        bool seeking,
        double position,
        double duration,
        long? length,
        long forwardBytes,
        double bytesPerSecond,
        double? secondsSinceLastReceived)
    {
        if (userPaused || seeking || position < 1)
        {
            return false;
        }

        if (duration > 0 && duration - position < PlaybackNetworkPolicy.AudioStallEndMargin.TotalSeconds)
        {
            return false;
        }

        if (length is not { } total || forwardBytes >= total)
        {
            return false;
        }

        if (bytesPerSecond > 0)
        {
            return false;
        }

        return secondsSinceLastReceived is not { } silence || silence >= SilenceTimeout.TotalSeconds;
    }
}
