// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 将下载引擎的错误描述压缩为分P行内可读的一句话.
/// </summary>
public static partial class DownloadErrorDetail
{
    /// <summary>
    /// 去掉内部临时文件路径噪声；权限类错误附加可操作的引导文本.
    /// 传入 <c>null</c> 或空白时返回空串.
    /// </summary>
    /// <param name="error">引擎给出的原始错误描述.</param>
    /// <param name="diskAdvice">磁盘类错误的本地化引导文本（如「磁盘读写失败，请检查下载目录的剩余空间和权限。」），可为空.</param>
    public static string Format(string? error, string? diskAdvice)
    {
        if (string.IsNullOrEmpty(error))
            return string.Empty;

        var text = AccessDeniedPathPattern().Replace(error, string.Empty);
        text = FilePathPattern().Replace(text, string.Empty);
        text = text.Replace('\'', ' ').Replace('"', ' ');
        text = WhitespacePattern().Replace(text, " ").Trim(' ', '：', ':', '。', '；', ';', '（', '(', '）', ')');
        if (text.Length == 0)
            text = error;

        if (!string.IsNullOrEmpty(diskAdvice)
            && (error.Contains("denied", StringComparison.OrdinalIgnoreCase) || error.Contains("权限", StringComparison.Ordinal))
            && !text.Contains(diskAdvice, StringComparison.Ordinal))
        {
            text = $"{text.TrimEnd('。')}。{diskAdvice}";
        }

        return text;
    }

    [GeneratedRegex("Access to the path '.+?' is denied\\.?", RegexOptions.IgnoreCase)]
    private static partial Regex AccessDeniedPathPattern();

    [GeneratedRegex(@"[A-Za-z]:[\\/][^'""，。）)\s]+")]
    private static partial Regex FilePathPattern();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex WhitespacePattern();
}
