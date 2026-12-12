// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial record DownloadPlaybackFile(string Path, string Title, string VideoId, string PartId, string? EpisodeId = null, string? Quality = null, string? OriginalTitle = null, int? PartNumber = null)
{
    internal DownloadPlaybackFile MergeMetadata(DownloadPlaybackFile incoming)
        => VideoId != incoming.VideoId || PartId != incoming.PartId ? incoming : this with
        {
            Quality = Quality ?? incoming.Quality,
            PartNumber = PartNumber ?? incoming.PartNumber,
            OriginalTitle = OriginalTitle ?? incoming.OriginalTitle,
        };

    internal DownloadPlaybackFile WithPartNumber(IReadOnlyDictionary<string, (string Cid, int Index)> completed)
        => completed.TryGetValue(Path, out var part) && part.Cid == PartId && part.Index > 0
            ? this with { PartNumber = part.Index }
            : this;

    internal static int? SingleNumber(IEnumerable<DownloadPlaybackFile> media, HashSet<string> paths)
    {
        if (paths.Count == 0)
            return null;

        var indexed = media.Where(file => paths.Contains(file.Path)).ToArray();
        if (!paths.SetEquals(indexed.Select(file => file.Path)))
            return null;

        var parts = indexed.GroupBy(item => (item.VideoId, item.PartId)).Take(2).ToArray();
        if (parts.Length != 1 || string.IsNullOrWhiteSpace(parts[0].Key.VideoId) || string.IsNullOrWhiteSpace(parts[0].Key.PartId))
            return null;

        var numbers = parts[0].Select(item => item.PartNumber).Where(number => number > 0).Distinct().Take(2).ToArray();
        return numbers.Length == 1 ? numbers[0] : null;
    }
}
