// Copyright (c) Bili Copilot. All rights reserved.

using System.Globalization;
using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 字幕文件（srt/vtt/ass）预览解析的纯逻辑：提取起止时间与正文，供下载管理页内联预览.
/// </summary>
internal static partial class SubtitlePreviewText
{
    /// <summary>
    /// 单条字幕.
    /// </summary>
    internal sealed record Entry(TimeSpan Start, TimeSpan End, string Text);

    /// <summary>
    /// 解析字幕文件文本为预览条目；无法识别时返回空数组.
    /// </summary>
    internal static Entry[] Parse(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return [];
        }

        content = content.TrimStart('﻿');
        if (content.Contains("[Events]", StringComparison.OrdinalIgnoreCase)
            || content.StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase))
        {
            return ParseAss(content);
        }

        return ParseSrtLike(content);
    }

    /// <summary>
    /// 把预览条目渲染为只读文本（每行：时间 → 正文）.
    /// </summary>
    internal static string Render(IReadOnlyList<Entry> entries, int maxEntries = 400)
    {
        var builder = new StringBuilder();
        foreach (var entry in entries.Take(maxEntries))
        {
            builder.AppendLine($"{DurationFormatter.Format(entry.Start)} → {DurationFormatter.Format(entry.End)}  {entry.Text}");
        }

        if (entries.Count > maxEntries)
        {
            builder.AppendLine($"... 共 {entries.Count} 条，仅预览前 {maxEntries} 条");
        }

        return builder.ToString().TrimEnd();
    }

    private static Entry[] ParseAss(string content)
    {
        var entries = new List<Entry>();
        var inEvents = false;
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("[Events]", StringComparison.OrdinalIgnoreCase))
            {
                inEvents = true;
                continue;
            }

            if (line.StartsWith('[') && !line.StartsWith("[Events]", StringComparison.OrdinalIgnoreCase))
            {
                inEvents = false;
            }

            if (!inEvents || !line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Dialogue: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text
            var parts = line.Substring("Dialogue:".Length).Split(',', 10);
            if (parts.Length < 10)
            {
                continue;
            }

            if (!TryParseAssTime(parts[1].Trim(), out var start) || !TryParseAssTime(parts[2].Trim(), out var end))
            {
                continue;
            }

            var text = AssTagRegex().Replace(parts[9], string.Empty).Replace("\\N", " ").Replace("\\n", " ").Trim();
            if (text.Length > 0)
            {
                entries.Add(new Entry(start, end, text));
            }
        }

        return [.. entries.OrderBy(entry => entry.Start)];
    }

    private static Entry[] ParseSrtLike(string content)
    {
        var entries = new List<Entry>();
        var blocks = SrtBlockRegex().Split(content.Replace("\r\n", "\n"));
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var timingIndex = Array.FindIndex(lines, line => line.Contains("-->", StringComparison.Ordinal));
            if (timingIndex < 0)
            {
                continue;
            }

            var timing = lines[timingIndex];
            var arrow = timing.IndexOf("-->", StringComparison.Ordinal);
            var startText = timing[..arrow].Trim();
            var endText = timing[(arrow + 3)..].Trim();
            // vtt 尾部可能带位置信息，按空白截断.
            endText = endText.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? endText;
            if (!TryParseSrtTime(startText, out var start) || !TryParseSrtTime(endText, out var end))
            {
                continue;
            }

            var text = string.Join(' ', lines.Skip(timingIndex + 1).Select(line => line.Trim())).Trim();
            text = VttTagRegex().Replace(text, string.Empty).Trim();
            if (text.Length > 0)
            {
                entries.Add(new Entry(start, end, text));
            }
        }

        return [.. entries];
    }

    private static bool TryParseSrtTime(string value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        value = value.Trim().Replace(',', '.');
        return TimeSpan.TryParseExact(value, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out result)
            || TimeSpan.TryParseExact(value, @"mm\:ss\.fff", CultureInfo.InvariantCulture, out result);
    }

    private static bool TryParseAssTime(string value, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        return TimeSpan.TryParseExact(value.Trim(), @"h\:mm\:ss\.ff", CultureInfo.InvariantCulture, out result);
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex AssTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex VttTagRegex();

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex SrtBlockRegex();
}
