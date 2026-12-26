// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Models;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliCopilot.UI.ViewModels.Core;

internal sealed record DownloadHistoryEntry(string Title, Uri? Cover, string? Author, string Detail, string Folder, string[] Paths,
    DownloadPlaybackFile[]? Media = null, string? GroupKey = null, EntertainmentType? PgcType = null, string[]? OwnedDanmakuPaths = null);

[JsonSerializable(typeof(DownloadHistoryEntry[]))]
[JsonSerializable(typeof(DownloadHistoryEntry))]
internal sealed partial class DownloadHistoryJsonContext : JsonSerializerContext;

internal enum DownloadHistoryState
{
    Unavailable,
    Missing,
    Loaded,
    Recovered,
}

internal sealed class DownloadHistoryStore(string path, ILogger logger)
{
    internal DownloadHistoryState State { get; private set; }

    internal IReadOnlyList<DownloadHistoryEntry> Read(string videoLabel)
    {
        State = DownloadHistoryState.Unavailable;
        var index = ReadMediaIndex(includeSidecars: true);
        var entries = new List<DownloadHistoryEntry>();
        try
        {
            byte[] content;
            try
            {
                content = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (index is null)
                    return entries;

                // 仅没有历史文件的旧版才从混流索引导入。空库代表用户已清空记录。
                foreach (var file in index.Values.Where(file => IsIndexedMedia(file.Path) && File.Exists(file.Path)))
                {
                    entries.Add(new(file.Title, null, null, videoLabel, Path.GetDirectoryName(file.Path)!, [file.Path], [file], OwnedDanmakuPaths: []));
                }

                State = DownloadHistoryState.Missing;
                return entries;
            }

            if (ReadEntries(content, entries))
            {
                State = DownloadHistoryState.Loaded;
            }
            else
            {
                // 备份失败时仍展示已读取的记录，但不允许后续完成的任务覆盖原件。
                File.Copy(path, $"{path}.{Guid.NewGuid():N}.bak");
                State = DownloadHistoryState.Recovered;
                logger.LogWarning("下载历史存在损坏的记录，已保留原件");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "读取或备份下载记录失败");
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var media = (entry.Media ?? []).Concat(entry.Paths.Where(IsIndexedMedia)
                .Select(p => index?.GetValueOrDefault(p)).OfType<DownloadPlaybackFile>())
                .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray();

            // 旧版会把自动发现的 XML 写入 Paths。只有引擎独立登记过同一路径才可迁移为下载产物。
            var xml = entry.Paths.Where(DownloadFileName.IsDanmaku);
            var owned = entry.OwnedDanmakuPaths is { } explicitPaths
                ? xml.Intersect(explicitPaths, StringComparer.OrdinalIgnoreCase)
                : xml.Where(p => index?.GetValueOrDefault(p) is { } owner
                    && (media.Length == 0 || media.Any(file => file.VideoId == owner.VideoId && file.PartId == owner.PartId)));
            entries[i] = entry with { Media = media, OwnedDanmakuPaths = [.. owned] };
        }

        return entries;
    }

    private static bool ReadEntries(ReadOnlySpan<byte> content, List<DownloadHistoryEntry> entries)
    {
        var reader = new Utf8JsonReader(content);
        var intact = true;
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
                return false;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                    return !reader.Read() && intact;

                // 先读完整个 JSON 值。某项字段类型错误时，下一条记录仍可独立解析。
                using var item = JsonDocument.ParseValue(ref reader);
                DownloadHistoryEntry? entry;
                try
                {
                    entry = item.Deserialize(DownloadHistoryJsonContext.Default.DownloadHistoryEntry);
                }
                catch (JsonException)
                {
                    intact = false;
                    continue;
                }

                if (entry is not { Paths.Length: > 0, Title: not null, Detail: not null, Folder: not null })
                {
                    intact = false;
                    continue;
                }

                var paths = entry.Paths.Where(p => !string.IsNullOrWhiteSpace(p) && !p.Contains('\0'))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (paths.Count == 0)
                {
                    intact = false;
                    continue;
                }

                var media = entry.Media?.Where(file => file is { Path.Length: > 0, Title: not null, VideoId.Length: > 0, PartId.Length: > 0 }
                    && DownloadFileName.IsMedia(file.Path) && paths.Contains(file.Path)).ToArray();
                intact &= paths.Count == entry.Paths.Length && media?.Length == entry.Media?.Length;
                entries.Add(entry with { Paths = [.. paths], Media = media });
            }
        }
        catch (JsonException)
        {
            // 文件截断时保留此前完整的条目。
        }

        return false;
    }

    private static bool IsIndexedMedia(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4a";

    internal Dictionary<string, DownloadPlaybackFile>? ReadMediaIndex(bool includeSidecars = false)
    {
        var indexPath = Path.Combine(Path.GetDirectoryName(path)!, "BBDownT.outputs");
        try
        {
            return File.ReadLines(indexPath).Select(line => line.Split('\t', 2))
                .Where(fields => fields.Length == 2 && Path.IsPathFullyQualified(fields[1]) && !fields[1].Contains('\0')
                    && (includeSidecars || IsIndexedMedia(fields[1])))
                .Select(fields => (Identity: fields[0].Split(':', 2), Path: fields[1]))
                .Where(entry => entry.Identity is [{ Length: > 0 }, { Length: > 0 }])
                .Select(entry => new DownloadPlaybackFile(entry.Path, Path.GetFileNameWithoutExtension(entry.Path),
                    entry.Identity[0], entry.Identity[1]))
                .Reverse()
                .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "读取下载媒体索引失败");
            return null;
        }
    }

    internal bool Save(DownloadHistoryEntry[] entries)
    {
        if (State == DownloadHistoryState.Unavailable)
            return false;

        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporaryPath, JsonSerializer.SerializeToUtf8Bytes(entries, DownloadHistoryJsonContext.Default.DownloadHistoryEntryArray));
            File.Move(temporaryPath, path, overwrite: State != DownloadHistoryState.Missing);
            State = DownloadHistoryState.Loaded;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogError(ex, "保存下载记录失败");
            return false;
        }
    }
}
