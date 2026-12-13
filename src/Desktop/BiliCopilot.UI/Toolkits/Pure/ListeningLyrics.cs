// Copyright (c) Bili Copilot. All rights reserved.

using System.Globalization;
using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

public sealed record ListeningWord(double Start, double End, string Text);

public sealed record ListeningLine(double Start, double End, string Text, IReadOnlyList<ListeningWord> Words);

public sealed record ListeningTrack(string Title, string Artist, string Album, double Duration, IReadOnlyList<ListeningLine> Lines)
{
    public long? LibraryId { get; init; }
}

/// <summary>歌词与字幕共用秒数时间轴，区间包含开始时间，不包含结束时间。</summary>
public static partial class ListeningLyrics
{
    // 内部用毫秒计算，避免偏移和副歌复用时的浮点误差。LRC 正 offset 表示提前显示。
    private readonly record struct Cue(long Start, long? End, string Text, long RepeatShift = 0);

    public static IReadOnlyList<ListeningLine> Parse(string text, double duration)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var rows = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var cues = new List<Cue>();
        var offset = 0;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i].Trim();
            if (row.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && row.EndsWith(']'))
            {
                if (int.TryParse(row.AsSpan(8, row.Length - 9), CultureInfo.InvariantCulture, out var value))
                {
                    offset = value;
                }

                continue;
            }

            if (row.StartsWith('['))
            {
                AddLyrics(row, cues);
                continue;
            }

            var arrow = row.IndexOf("-->", StringComparison.Ordinal);
            if (arrow > 0
                && TryTime(row[..arrow].Trim(), out var start)
                && TryTime(row[(arrow + 3)..].Trim().Split(' ', 2)[0], out var end) && end > start)
            {
                var body = i + 1;
                while (i + 1 < rows.Length && !string.IsNullOrWhiteSpace(rows[i + 1]))
                {
                    i++;
                }

                var caption = string.Join('\n', rows, body, i + 1 - body);
                cues.Add(new(start, end, SubtitleMarkup().Replace(caption, string.Empty).Trim()));
            }
        }

        // 空时间标签只结束上一行，间奏期间不高亮歌词。
        var limit = duration > 0 && double.IsFinite(duration) ? duration : double.MaxValue;
        var ordered = cues.OrderBy(cue => cue.Start).ToArray();
        var result = new List<ListeningLine>(ordered.Length);
        for (var i = 0; i < ordered.Length; i++)
        {
            var cue = ordered[i];
            var first = i;
            while (i + 1 < ordered.Length && ordered[i + 1].Start == cue.Start)
            {
                i++;
            }

            if (first != i)
            {
                // 双语歌词常把原文和译文分成两行，共用同一个时间标签。
                var texts = ordered[first..(i + 1)].Select(row => row.Text).Where(value => value.Length > 0).Distinct().ToArray();
                cue = cue with { Text = texts.Length == 1 ? texts[0] : WordTag().Replace(string.Join('\n', texts), string.Empty) };
            }

            var start = Math.Max(0, (cue.Start - offset) / 1000d);
            var end = i + 1 < ordered.Length ? Math.Min(limit, (ordered[i + 1].Start - offset) / 1000d) : limit;
            if (cue.End is long until)
            {
                end = Math.Min(end, (until - offset) / 1000d);
            }

            if (end > start && cue.Text.Length > 0)
            {
                var line = cue.Text.Contains('<') ? ReadWords(cue, offset, start, end) : new(start, end, cue.Text, []);
                if (line.End > line.Start && !string.IsNullOrWhiteSpace(line.Text))
                {
                    result.Add(line);
                }
            }
        }

        return result;
    }

    public static int FindIndex(IReadOnlyList<ListeningLine> lines, double seconds)
        => FindIndex(lines, seconds, out _);

    /// <summary>间奏中当前行号为 -1，下一行号仍指向即将播放的歌词，曲终则为总行数。</summary>
    public static int FindIndex(IReadOnlyList<ListeningLine> lines, double seconds, out int nextIndex)
    {
        var low = 0;
        var high = lines.Count;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (lines[middle].Start <= seconds)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        nextIndex = low;
        return low > 0 && seconds < lines[low - 1].End ? low - 1 : -1;
    }

    public static string SuggestQuery(string title, string? author)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var open = title.IndexOf('《');
        var close = title.IndexOf('》', open + 1);
        if (open >= 0 && close > open + 1)
        {
            return title[(open + 1)..close].Trim();
        }

        var query = VideoLabels().Replace(title.Trim(), " ").Trim();
        if (!string.IsNullOrWhiteSpace(author) && query.StartsWith(author + " - ", StringComparison.OrdinalIgnoreCase))
        {
            query = query[(author.Length + 3)..];
        }

        return Separators().Replace(query, " ").Trim();
    }

    private static void AddLyrics(string row, List<Cue> cues)
    {
        var times = new List<long>();
        var position = 0;
        while (position < row.Length && row[position] == '[')
        {
            var close = row.IndexOf(']', position);
            if (close < 0 || !TryTime(row[(position + 1)..close], out var time))
            {
                break;
            }

            times.Add(time);
            position = close + 1;
            while (position < row.Length && char.IsWhiteSpace(row[position]))
            {
                position++;
            }
        }

        var content = row[position..];
        // 防止包含大量重复时间标签和长逐词内容的异常行展开为巨量词条。
        if (content.Contains('<') && (long)times.Count * content.Length > 4 * 1024 * 1024)
        {
            return;
        }

        foreach (var time in times)
        {
            cues.Add(new(time, null, content, time - times[0]));
        }
    }

    private static ListeningLine ReadWords(Cue cue, int offset, double start, double end)
    {
        var words = new List<ListeningWord>();
        var position = 0;
        var from = start;
        foreach (Match tag in WordTag().Matches(cue.Text))
        {
            if (!TryTime(tag.Groups[1].Value, out var time))
            {
                continue;
            }

            var to = Math.Clamp((time + cue.RepeatShift - offset) / 1000d, from, end);
            if (tag.Index > position)
            {
                if (to <= from)
                {
                    return new(start, end, WordTag().Replace(cue.Text, string.Empty), []);
                }

                words.Add(new(from, to, cue.Text[position..tag.Index]));
            }

            position = tag.Index + tag.Length;
            from = to;
        }

        if (position == 0)
        {
            return new(start, end, cue.Text, []);
        }

        if (position < cue.Text.Length)
        {
            if (from >= end)
            {
                return new(start, end, WordTag().Replace(cue.Text, string.Empty), []);
            }

            words.Add(new(from, end, cue.Text[position..]));
        }
        else
        {
            end = from;
        }

        return new(start, end, string.Concat(words.Select(word => word.Text)), words);
    }

    private static bool TryTime(string value, out long milliseconds)
    {
        milliseconds = 0;
        var match = Timestamp().Match(value);
        if (!match.Success)
        {
            return false;
        }

        var hours = match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        var minutes = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        var fraction = int.Parse(match.Groups[4].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
        milliseconds = (((hours * 60L) + minutes) * 60000) + (seconds * 1000) + fraction;
        return !match.Groups[1].Success || minutes < 60;
    }

    [GeneratedRegex(@"^(?:([0-9]{1,7}):)?([0-9]{1,7}):([0-5][0-9])(?:[.,]([0-9]{1,3}))?$")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"<([0-9:.,]{4,23})>")]
    private static partial Regex WordTag();

    [GeneratedRegex(@"</?(?:i|b|u|font)(?:\s+[^<>]*)?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubtitleMarkup();

    [GeneratedRegex(@"^P[0-9]+[.、\s-]+|【[^【】]*】|[\[(（](?:Official\s+)?(?:Music\s+Video|MV|Video|Audio|Lyrics?|重制版|高清)[\])）]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VideoLabels();

    [GeneratedRegex(@"(?:[\s|｜—–]|(?<=\s)-(?=\s))+")]
    private static partial Regex Separators();
}
