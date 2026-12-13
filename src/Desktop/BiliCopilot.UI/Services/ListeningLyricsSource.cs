// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.Net;
using System.Text.Json;

namespace BiliCopilot.UI.Services;

/// <summary>手动搜索或启用自动匹配后发送关键词。使用独立客户端，曲长只在本机参与排序。</summary>
public static class ListeningLyricsSource
{
    private static readonly ListeningLyricsClient Client = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 4 * 1024 * 1024,
    });

    public static Task<IReadOnlyList<ListeningTrack>> SearchAsync(string query, double duration, CancellationToken cancellationToken)
        => Client.SearchAsync(query, duration, cancellationToken);

    internal static async Task<IReadOnlyList<ListeningLine>> ReadFileAsync(string path, double duration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Path.GetExtension(path).ToLowerInvariant() is not (".srt" or ".lrc"))
        {
            throw new InvalidDataException();
        }

        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        if (stream.Length > 2 * 1024 * 1024)
        {
            throw new InvalidDataException();
        }

        string text;
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            // 旧的中文歌词文件可能是无 BOM 的 GBK，按 GB18030 兼容读取。
            stream.Position = 0;
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(54936) ?? throw new InvalidDataException();
            using var reader = new StreamReader(stream, encoding);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var lines = await Task.Run(() => ListeningLyrics.Parse(text, duration), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return lines.Count > 0 ? lines : throw new InvalidDataException();
    }
}

internal sealed class ListeningLyricsClient(HttpClient client)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _retryAfter;

    public async Task<IReadOnlyList<ListeningTrack>> SearchAsync(string query, double duration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        query = query.Trim();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_retryAfter > DateTimeOffset.UtcNow)
            {
                throw new HttpRequestException(null, null, HttpStatusCode.TooManyRequests);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query)));
            request.Headers.UserAgent.ParseAdd($"Bili.Copilot/{typeof(ListeningLyricsSource).Assembly.GetName().Version} (https://github.com/MangMax/Bili.Copilot)");
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode && response.Headers.RetryAfter is { } retry)
            {
                var earliest = retry.Date ?? DateTimeOffset.UtcNow + retry.Delta.GetValueOrDefault();
                _retryAfter = earliest.AddMilliseconds(Random.Shared.Next(200, 500));
            }

            response.EnsureSuccessStatusCode();
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                throw new HttpRequestException();
            }

            var content = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var json = JsonDocument.Parse(content);
            return ReadTracks(json.RootElement, query, duration, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException(null, exception, HttpStatusCode.RequestTimeout);
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException(null, exception);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ListeningTrack[] ReadTracks(JsonElement records, string query, double duration, CancellationToken cancellationToken)
    {
        if (records.ValueKind != JsonValueKind.Array)
        {
            throw new HttpRequestException();
        }

        var tracks = new List<ListeningTrack>();
        foreach (var record in records.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.ValueKind != JsonValueKind.Object
                || (record.TryGetProperty("instrumental", out var instrumental) && instrumental.ValueKind == JsonValueKind.True))
            {
                continue;
            }

            var title = ReadText(record, "trackName");
            var lyrics = ReadText(record, "syncedLyrics");
            if (title.Length == 0 || lyrics.Length == 0
                || !record.TryGetProperty("duration", out var length) || length.ValueKind != JsonValueKind.Number
                || !length.TryGetDouble(out var seconds) || !(seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds))
            {
                continue;
            }

            var lines = ListeningLyrics.Parse(lyrics, seconds);
            if (lines.Count > 0)
            {
                if (record.TryGetProperty("hasWordSync", out var sync) && sync.ValueKind == JsonValueKind.True)
                {
                    lines = WithWordTimings(lines, ReadText(record, "lyricsfile"));
                }

                tracks.Add(new(title, ReadText(record, "artistName"), ReadText(record, "albumName"), seconds, lines)
                {
                    LibraryId = record.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                        && id.TryGetInt64(out var number) ? number : null,
                });
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var keywords = Normalize(query);
        return [.. tracks.OrderBy(track => MatchRank(track, keywords))
            .ThenBy(track => duration > 0 && double.IsFinite(duration) ? Math.Abs(track.Duration - duration) : 0)];
    }

    private static string ReadText(JsonElement record, string name)
        => record.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    // LRCLIB 的 syncedLyrics 只保留行时间。可选的 Lyricsfile 里仅识别服务端输出的简单词条，
    // 不展开 YAML 引用或执行标签。时间、文本或结构不符时保留原来的 LRC 行。
    private static ListeningLine[] WithWordTimings(IReadOnlyList<ListeningLine> lines, string file)
    {
        var result = lines.ToArray();
        var rows = file.ReplaceLineEndings("\n").Split('\n');
        var index = 0;
        for (var i = 0; i + 3 < rows.Length && index < result.Length; i++)
        {
            if (!rows[i].StartsWith("- text: ", StringComparison.Ordinal) || rows[i + 3] != "  words:"
                || !ReadTime(rows[i + 1], "  start_ms: ", out var start)
                || !ReadTime(rows[i + 2], "  end_ms: ", out var end))
            {
                continue;
            }

            // LRC 使用厘秒，原始词条使用毫秒。
            while (index < result.Length && result[index].Start < start - 0.01)
            {
                index++;
            }

            if (index == result.Length || Math.Abs(result[index].Start - start) > 0.01)
            {
                continue;
            }

            var line = result[index];
            end = Math.Min(end, line.End);
            var words = new List<ListeningWord>();
            for (var j = i + 4; j + 1 < rows.Length && rows[j].StartsWith("  - text: ", StringComparison.Ordinal); j += 2)
            {
                if (!ReadTime(rows[j + 1], "    start_ms: ", out var from) || from < line.Start - 0.01 || from >= end
                    || (words.Count > 0 && from <= words[^1].Start))
                {
                    words.Clear();
                    break;
                }

                var text = rows[j][10..];
                if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
                {
                    text = text[1..^1].Replace("''", "'", StringComparison.Ordinal);
                }

                if (words.Count > 0)
                {
                    words[^1] = words[^1] with { End = from };
                }

                words.Add(new(Math.Max(from, line.Start), end, text));
            }

            if (words.Count > 0 && string.Concat(words.Select(word => word.Text)) == line.Text)
            {
                result[index] = line with { End = end, Words = words };
            }
        }

        return result;

        static bool ReadTime(string row, string prefix, out double seconds)
        {
            seconds = 0;
            if (!row.StartsWith(prefix, StringComparison.Ordinal) || !long.TryParse(row.AsSpan(prefix.Length), out var time) || time < 0)
            {
                return false;
            }

            seconds = time / 1000d;
            return true;
        }
    }

    private static string Normalize(string value) => string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static int MatchRank(ListeningTrack track, string query)
    {
        var title = Normalize(track.Title);
        var artist = Normalize(track.Artist);
        if (title == query || title + artist == query || artist + title == query)
        {
            return 0;
        }

        return title.Contains(query, StringComparison.Ordinal) || query.Contains(title, StringComparison.Ordinal) ? 1 : 2;
    }
}
