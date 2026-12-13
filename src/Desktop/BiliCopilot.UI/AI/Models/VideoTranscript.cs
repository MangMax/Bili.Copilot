// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Context;
using System.Buffers;
using System.Text.Json;

namespace BiliCopilot.UI.AI.Models;

/// <summary>Model responses refer to cue numbers. Playback times only ever come from this episode's own timeline.</summary>
internal sealed record VideoTranscript(string Content, IReadOnlyList<int> Seconds, bool Sampled)
{
    internal static VideoTranscript Create(VideoTaskInput input, IReadOnlyList<AISubtitleCue> source, int? context)
    {
        var rows = source.Where(c => double.IsFinite(c.StartSeconds) && c.StartSeconds is >= 0 and < int.MaxValue
            && (input.DurationSeconds <= 0 || c.StartSeconds < input.DurationSeconds)
            && !string.IsNullOrWhiteSpace(c.Content))
            .OrderBy(c => c.StartSeconds)
            .GroupBy(c => (int)c.StartSeconds)
            .Select(g => (Time: g.Key, Text: string.Join(" ", g.Select(c => c.Content.Trim()))))
            .ToList();
        if (rows.Count == 0)
        {
            throw new InvalidDataException("本集没有可用的带时间字幕，未请求模型。");
        }

        var limit = Math.Clamp((context ?? 16384) - 3072, 512, 48000);
        var count = rows.Count;
        var budget = rows.Sum(x => (long)x.Text.Length + 14);
        if (budget > limit)
        {
            count = Math.Max(1, (int)(count * (double)limit / budget));
        }

        var sampled = count != rows.Count;
        var timestamps = new List<int>(count);
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        writer.WriteStartObject();
        writer.WriteString("title", input.Title.AsSpan(0, Math.Min(input.Title.Length, 300)));
        if (input.DurationSeconds > 0 && double.IsFinite(input.DurationSeconds))
        {
            writer.WriteNumber("seconds", input.DurationSeconds);
        }

        writer.WriteStartArray("cues");
        var remaining = limit;
        for (var i = 0; i < count; i++)
        {
            var row = rows[(int)((long)i * (rows.Count - 1) / Math.Max(1, count - 1))];
            var length = budget <= limit ? row.Text.Length : Math.Min(row.Text.Length, Math.Max(1, remaining / (count - i) - 14));
            if (length < row.Text.Length && char.IsHighSurrogate(row.Text[length - 1]))
            {
                length--;
            }

            sampled |= length != row.Text.Length;
            remaining -= length + 14;
            timestamps.Add(row.Time);
            writer.WriteStartArray();
            writer.WriteNumberValue(i);
            writer.WriteNumberValue(row.Time);
            writer.WriteStringValue(row.Text.AsSpan(0, length));
            writer.WriteEndArray();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return new(Encoding.UTF8.GetString(bytes.WrittenSpan), timestamps, sampled);
    }

    internal VideoTaskResult Parse(string text, bool chapters)
    {
        var json = text.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal) && json.EndsWith("```", StringComparison.Ordinal) && json.IndexOf('\n') is var first and >= 0 && first + 4 <= json.Length)
        {
            json = json[(first + 1)..^3].Trim();
        }

        if (json.Length is 0 or > 64000)
        {
            throw InvalidResult();
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 6 });
        var answer = document.RootElement;
        if (answer.ValueKind != JsonValueKind.Object)
        {
            throw InvalidResult();
        }

        var summary = string.Empty;
        if (!chapters)
        {
            summary = ReadText(answer, "summary", 5000);
        }

        var items = new List<VideoChapter>();
        if (answer.TryGetProperty("chapters", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 60)
            {
                throw InvalidResult();
            }

            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("cue", out var value)
                    || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var index)
                    || index < 0 || index >= Seconds.Count
                    || items.Count > 0 && items[^1].Seconds >= Seconds[index])
                {
                    throw InvalidResult();
                }

                items.Add(new(Seconds[index], ReadText(entry, "title", 120).ReplaceLineEndings(" ")));
            }
        }

        if (chapters && items.Count == 0)
        {
            throw InvalidResult();
        }

        if (Sampled)
        {
            summary = (summary + "\n\n字幕较长，本次仅分析了沿时间线选取的片段。").Trim();
        }

        return new(summary, items);
    }

    private static string ReadText(JsonElement item, string field, int limit)
    {
        if (!item.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String
            || value.GetString()?.Trim() is not { Length: > 0 } text || text.Length > limit)
        {
            throw InvalidResult();
        }

        return text;
    }

    private static InvalidDataException InvalidResult()
        => new("模型返回的结果不完整或引用了无效的字幕位置，请重试或更换模型。");
}
