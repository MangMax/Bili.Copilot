// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 分P传输行的字节与百分比文案拼装，供单测覆盖拼接规则.
/// </summary>
public static class DownloadTransferText
{
    // 恢复时引擎可能先重发无数据的等待通知。显式的 0 表示进度已重置。
    public static (long? Received, long? Total, double? Fraction) WaitingProgress(
        long? received, long? total, long? pausedReceived, long? pausedTotal)
    {
        if (received is null && pausedReceived is > 0)
        {
            received = pausedReceived;
            total ??= pausedTotal;
        }

        if (received is not > 0)
            return (null, null, null);

        return total is > 0 && total >= received
            ? (received, total, (double)received.Value / total.Value)
            : (received, null, null);
    }

    public static string FormatDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
            return string.Empty;

        var duration = TimeSpan.FromSeconds(seconds);
        var minutes = duration.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
        return duration.TotalHours >= 1 ? $"{(long)duration.TotalHours}:{minutes}" : minutes;
    }

    /// <summary>
    /// 生成「153 MB / 159 MB · 96%」式的前缀文本；未知总长度显示为「—」，
    /// 仅在进度介于 0 与 1 之间时附加百分比，避免满格或零值的噪声.
    /// </summary>
    public static string FormatProgressPrefix(string receivedText, string? totalText, double? progress, bool includePercent = true)
    {
        var text = $"{receivedText} / {totalText ?? "—"}";
        if (includePercent && progress is > 0 and < 1)
        {
            text += $" · {progress * 100:F0}%";
        }

        return text;
    }
}
