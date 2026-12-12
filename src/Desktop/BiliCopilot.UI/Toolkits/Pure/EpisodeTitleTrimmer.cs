// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 分P标题的冗余信息剥离：B 站多分P视频的分P标题往往形如
/// 「系列名(001)——真正的分P标题」，系列名与编号在外层 UI（卡片标题、P 序号列）已经存在，
/// 原样展示等于同一信息重复两三遍，还把真正区分各集的内容挤进省略号.
/// </summary>
public static partial class EpisodeTitleTrimmer
{
    private static readonly string[] SeriesSeparators = ["——", "—", "–"];

    /// <summary>
    /// 去掉分P标题里重复的系列名与序号包装（如「(001)——」），无包装时原样返回.
    /// </summary>
    /// <param name="partTitle">分P原始标题.</param>
    /// <param name="videoTitle">视频总标题；用于剥离重复出现的系列名前缀.</param>
    public static string Trim(string? partTitle, string? videoTitle)
    {
        if (string.IsNullOrWhiteSpace(partTitle))
        {
            return string.Empty;
        }

        var title = partTitle.Trim();
        // 系列名往往是总标题在分隔符前的部分（「C#语言入门详解——刘铁猛（33集全）」→「C#语言入门详解」），
        // 完整总标题反而很少原样出现在分P标题开头，两种写法都要剥.
        if (!string.IsNullOrEmpty(videoTitle))
        {
            var series = videoTitle.Split(SeriesSeparators, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            foreach (var prefix in new[] { videoTitle, series })
            {
                if (prefix.Length > 1 && title.StartsWith(prefix, StringComparison.Ordinal))
                {
                    title = title[prefix.Length..].Trim();
                    break;
                }
            }
        }

        var match = NumberWrapper().Match(title);
        if (match.Success)
        {
            title = NumberWrapper().Replace(title, string.Empty).Trim();
        }

        // 裁剪后为空或只剩数字时，保留原标题，避免与单独显示的 P 序号重复.
        return title.All(char.IsDigit) ? partTitle.Trim() : title;
    }

    [GeneratedRegex(@"^[（(][\d.]+[)）]\s*[-—–]+\s*")]
    private static partial Regex NumberWrapper();
}
