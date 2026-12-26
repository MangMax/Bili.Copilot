// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.ViewModels.Core;
using Richasy.BiliKernel.Models;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BiliCopilot.UI.Toolkits;

internal sealed record DownloadQueuePart(string VideoId, string Cid, string[] Paths)
{
    internal bool IsVerified(DownloadQueueItem item, IReadOnlyDictionary<string, DownloadPlaybackFile> index)
    {
        if (Paths is not { Length: > 0 } || string.IsNullOrWhiteSpace(VideoId) || string.IsNullOrWhiteSpace(Cid))
            return false;

        try
        {
            foreach (var path in Paths)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
                    || !index.TryGetValue(path, out var owner) || owner.VideoId != VideoId || owner.PartId != Cid)
                    return false;

                var relative = Path.GetRelativePath(item.OutputDirectory, path);
                if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    || relative.StartsWith(".bbdownt-work" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || new FileInfo(path) is not { Exists: true, Length: > 0 })
                    return false;
            }

            return item.Kind switch
            {
                DownloadKind.Video => Paths.Count(IsVideo) == 1,
                DownloadKind.Audio => Paths.Any(path => Path.GetExtension(path).Equals(".m4a", StringComparison.OrdinalIgnoreCase)),
                DownloadKind.Cover => Paths.Any(path => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp"),
                DownloadKind.Danmaku => Paths.Any(path => Path.GetExtension(path).ToLowerInvariant() is ".xml" or ".ass"),
                DownloadKind.Subtitles => Paths.Any(DownloadFileName.IsSubtitleFile),
                _ => false,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool IsVideo(string path) => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase);
}

internal sealed record DownloadQueueItem(
    long AccountId, Guid Id, string Title, Uri? Cover, string? Author, string? GroupKey, string? Quality,
    Dictionary<string, string>? Episodes, EntertainmentType? PgcType,
    string Url, string OutputDirectory, DownloadNamingProfile NamingProfile, string? CollectionTitle,
    string? CollectionId, int? CollectionIndex, bool IsMovie, string? Encoding, string? RequiredQuality,
    string? Pages, DownloadKind Kind, bool IncludeDanmaku, bool SkipAiSubtitles)
{
    public int[] RemovedParts { get; init; } = [];

    public int[] CanceledParts { get; init; } = [];

    public Dictionary<int, DownloadQueuePart> CompletedParts { get; init; } = [];

    public Dictionary<int, string> PartCids { get; init; } = [];

    public Dictionary<int, double> Durations { get; init; } = [];

    internal bool NeedsPartLookup => !string.IsNullOrEmpty(Pages) && !int.TryParse(Pages, out _)
        && (CompletedParts.Count > 0 || (PartCids.Count > 0 && (RemovedParts.Length > 0 || CanceledParts.Length > 0)));

    internal DownloadQueueItem MatchParts(Dictionary<int, string>? current)
    {
        // 查询失败时让引擎自行检查已有文件，保留用户明确取消或移除的选择。
        if (current is not { Count: > 0 })
            return this with { CompletedParts = [] };

        var byCid = current.Where(pair => pair.Key > 0 && long.TryParse(pair.Value, out var id) && id > 0)
            .GroupBy(pair => pair.Value)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Key);
        int Lookup(int index) => PartCids.TryGetValue(index, out var cid) && !string.IsNullOrEmpty(cid)
            ? byCid.GetValueOrDefault(cid) : index;

        var completed = new Dictionary<int, DownloadQueuePart>();
        foreach (var part in CompletedParts.Values)
        {
            if (part?.Cid is { } cid && byCid.TryGetValue(cid, out var number))
                completed[number] = part;
        }

        return this with
        {
            PartCids = current,
            RemovedParts = [.. RemovedParts.Select(Lookup).Where(index => index > 0).Distinct()],
            CanceledParts = [.. CanceledParts.Select(Lookup).Where(index => index > 0).Distinct()],
            CompletedParts = completed,
            Durations = Durations.Where(pair => Lookup(pair.Key) > 0)
                .DistinctBy(pair => Lookup(pair.Key)).ToDictionary(pair => Lookup(pair.Key), pair => pair.Value),
        };
    }

    internal DownloadQueueItem WithPartState(int index, DownloadPartStage? stage)
    {
        var completed = new Dictionary<int, DownloadQueuePart>(CompletedParts);
        completed.Remove(index);
        return this with
        {
            RemovedParts = stage == DownloadPartStage.Removed ? [.. RemovedParts, index] : RemovedParts,
            CanceledParts = stage == DownloadPartStage.Canceled ? [.. CanceledParts, index] : [.. CanceledParts.Where(i => i != index)],
            CompletedParts = completed,
        };
    }

    internal Dictionary<int, DownloadQueuePart> VerifiedParts(IReadOnlyDictionary<string, DownloadPlaybackFile>? index)
        => index is null ? [] : CompletedParts
            .Where(pair => pair.Key > 0 && !RemovedParts.Contains(pair.Key) && !CanceledParts.Contains(pair.Key)
                && pair.Value?.IsVerified(this, index) == true)
            .ToDictionary();

    public static DownloadQueueItem Create(long accountId, DownloadRequest request, string title, Uri? cover,
        string? author, string? groupKey, string? quality, IReadOnlyDictionary<string, string>? episodes, EntertainmentType? pgcType)
        => new(accountId, Guid.NewGuid(), title, cover, author, groupKey, quality,
            episodes is null ? null : new(episodes), pgcType, request.Url, Path.GetFullPath(request.OutputDirectory),
            request.NamingProfile, request.CollectionTitle, request.CollectionId, request.CollectionIndex, request.IsMovie,
            request.Encoding, request.RequiredQuality, request.Pages, request.Kind, request.IncludeDanmaku, request.SkipAiSubtitles);

    public DownloadRequest CreateRequest(string ffmpeg, string userAgent)
        => new(Url, OutputDirectory, ffmpeg)
        {
            WorkingDirectory = Path.Combine(OutputDirectory, ".bbdownt-work", Id.ToString("N")),
            // 旧命名分支不验证同名弹幕的归属，可能覆盖用户的 XML。
            NamingProfile = NamingProfile == DownloadNamingProfile.Legacy && (IncludeDanmaku || Kind == DownloadKind.Danmaku)
                ? DownloadNamingProfile.Standard
                : NamingProfile,
            CollectionTitle = CollectionTitle,
            CollectionId = CollectionId,
            CollectionIndex = CollectionIndex,
            IsMovie = IsMovie,
            UserAgent = userAgent,
            Encoding = Encoding,
            RequiredQuality = RequiredQuality,
            Pages = Pages,
            Kind = Kind,
            IncludeDanmaku = IncludeDanmaku,
            SkipAiSubtitles = SkipAiSubtitles,
        };
}

internal sealed class DownloadQueueStore(string root)
{
    internal void Save(DownloadQueueItem item)
    {
        var directory = Directory.CreateDirectory(AccountDirectory(item.AccountId));
        var path = Path.Combine(directory.FullName, $"{item.Id:N}.json");
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(item, DownloadQueueJsonContext.Default.DownloadQueueItem));
        File.Move(temporary, path, overwrite: true);
    }

    internal void Remove(DownloadQueueItem item)
        => File.Delete(Path.Combine(AccountDirectory(item.AccountId), $"{item.Id:N}.json"));

    internal bool RemoveTask(DownloadQueueItem item, Func<bool> deleteWorkspace)
    {
        Remove(item);
        if (deleteWorkspace())
            return true;

        Save(item);
        return false;
    }

    internal List<DownloadQueueItem> Read(long accountId, Action<Exception> reportFailure)
    {
        var items = new List<DownloadQueueItem>();
        string[] paths;
        try
        {
            paths = Directory.GetFiles(AccountDirectory(accountId), "*.json");
        }
        catch (DirectoryNotFoundException)
        {
            return items;
        }

        foreach (var path in paths)
        {
            try
            {
                var item = JsonSerializer.Deserialize(File.ReadAllBytes(path), DownloadQueueJsonContext.Default.DownloadQueueItem);
                if (item is null || item.AccountId != accountId || item.Id == Guid.Empty
                    || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) || id != item.Id
                    || string.IsNullOrEmpty(item.Title) || item.RemovedParts is null || item.Durations is null
                    || item.CanceledParts is null || item.CompletedParts is null || item.PartCids is null
                    || string.IsNullOrWhiteSpace(item.OutputDirectory) || !Path.IsPathFullyQualified(item.OutputDirectory)
                    || !Enum.IsDefined(item.Kind) || !Enum.IsDefined(item.NamingProfile)
                    || !Uri.TryCreate(item.Url, UriKind.Absolute, out var url)
                    || url.Scheme != Uri.UriSchemeHttps || url.Host != "www.bilibili.com")
                {
                    throw new InvalidDataException("下载队列记录无效。");
                }

                items.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
            {
                reportFailure(ex);
            }
        }

        return items;
    }

    private string AccountDirectory(long accountId) => Path.Combine(root, accountId.ToString(CultureInfo.InvariantCulture));
}

[JsonSerializable(typeof(DownloadQueueItem))]
internal sealed partial class DownloadQueueJsonContext : JsonSerializerContext;
