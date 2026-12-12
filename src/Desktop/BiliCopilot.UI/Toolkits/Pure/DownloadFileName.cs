// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Core;
using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

internal static partial class DownloadFileName
{
    [GeneratedRegex(@" \[(?:q(\d+)(?: [^\]]+)?|AVC|HEVC|AV1)\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex FormatSuffix();

    [GeneratedRegex(@"^(?:\[(?<label>P(?<number>\d+))\]\s*|(?<label>P?(?<number>\d+)) - |.+? - (?<label>S\d+E(?<number>\d+)) - )(?<title>.+)$")]
    private static partial Regex Episode();

    [GeneratedRegex(@"(?: \[BV[a-zA-Z0-9]+\])?(?: - P(?<part>\d+) - (?<name>.+))?$")]
    private static partial Regex CollectionSuffix();

    // BBDownT adds a language and optionally a numeric track ID and collision number.
    [GeneratedRegex(@"\.(?:ai-)?(?:[a-z]{2}|ase|arc|yue|chr|cho|fil|hak|tlh|mas|nan|lus|sdp|scn)(?:-[a-z0-9]{2,8})*(?:\.\d+){0,2}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LanguageSuffix();

    internal static string Stem(string path) => FormatSuffix().Replace(Path.GetFileNameWithoutExtension(path), string.Empty);

    internal static string Key(string path) => Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Stem(path));

    internal static string SubtitleStem(string path) => LanguageSuffix().Replace(Stem(path), string.Empty);

    internal static string? Folder(string? path, bool episode)
    {
        var directory = Path.GetDirectoryName(path);
        if (!episode && directory is not null && Path.GetFileName(directory).StartsWith("Season ", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(directory)))?.Equals("TV Shows", StringComparison.OrdinalIgnoreCase) == true)
            return Path.GetDirectoryName(directory);

        return directory;
    }

    internal static string? PartLabel(string path)
        => Episode().Match(Stem(path)) is { Success: true } match ? match.Groups["label"].Value : null;

    internal static (int Number, int Part) Order(string path)
    {
        var match = Episode().Match(Stem(path));
        if (!int.TryParse(match.Groups["number"].Value, out var number))
            return (int.MaxValue, 0);

        var partText = CollectionSuffix().Match(match.Groups["title"].Value).Groups["part"].Value;
        return (number, int.TryParse(partText, out var part) ? part : 0);
    }

    internal static string Title(string path, string fallback, string? original)
    {
        var match = Episode().Match(Stem(path));
        if (!match.Success)
            return original ?? fallback;

        var title = match.Groups["title"].Value;
        var suffix = CollectionSuffix().Match(title);
        if (suffix.Groups["part"].Success)
            return $"{original ?? title[..suffix.Index]} - P{suffix.Groups["part"].Value} - {suffix.Groups["name"].Value}";

        return original ?? EpisodeTitleTrimmer.Trim(suffix.Index > 0 ? title[..suffix.Index] : title, fallback);
    }
}

internal sealed class DownloadArtifactIndex
{
    private readonly Dictionary<string, string?> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _normalized = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _identities = new(StringComparer.OrdinalIgnoreCase);

    internal DownloadArtifactIndex(IEnumerable<string> mediaPaths, IEnumerable<DownloadPlaybackFile> files)
    {
        foreach (var file in files)
        {
            if (!string.IsNullOrWhiteSpace(file.VideoId) && !string.IsNullOrWhiteSpace(file.PartId))
                Add(_keys, file.Path, $"{file.VideoId}:{file.PartId}");
        }

        var audioStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in mediaPaths)
        {
            var normalized = DownloadFileName.Key(path);
            if (_keys.TryGetValue(path, out var key) && key is not null)
                _identities.Add(key);
            else if (Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
                _keys[path] = key = path;
            else
            {
                audioStems.Add(normalized);
                continue;
            }

            Add(_exact, ExactStem(path), key);
            Add(_normalized, normalized, key);
        }

        foreach (var stem in audioStems)
            _normalized.TryAdd(stem, stem);
    }

    // Never select an arbitrary identity when multiple videos share a basename.
    private static void Add(Dictionary<string, string?> map, string stem, string key)
        => map[stem] = map.TryGetValue(stem, out var previous) && !string.Equals(previous, key, StringComparison.OrdinalIgnoreCase) ? null : key;

    private static string ExactStem(string path)
        => Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path));

    private bool TryResolve(string stem, out string? key)
        => _exact.TryGetValue(stem, out key) || _normalized.TryGetValue(DownloadFileName.FormatSuffix().Replace(stem, string.Empty), out key);

    internal string Key(string path, bool subtitle)
    {
        if (_keys.TryGetValue(path, out var identity))
            return identity ?? path;

        var stem = ExactStem(path);
        if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            // A versioned XML without its own media may be left over from a different episode.
            if (_exact.TryGetValue(stem, out var exact))
                return exact ?? path;

            return _normalized.GetValueOrDefault(stem) ?? path;
        }

        if (TryResolve(stem, out var key))
            return key ?? path;

        if (subtitle)
        {
            stem = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, DownloadFileName.SubtitleStem(path));
            return TryResolve(stem, out key) && key is not null ? key : path;
        }

        return DownloadFileName.Key(path);
    }

    internal string EpisodeKey(string path, bool subtitle)
        => $"{Path.GetDirectoryName(path)}|{Key(path, subtitle)}";

    // Only a resolved playback identity can authorize deleting additional copies.
    private string DanmakuKey(string path)
    {
        var key = Key(path, false);
        return _identities.Contains(key) ? $"{Path.GetDirectoryName(path)}|{key}" : path;
    }

    internal IEnumerable<IGrouping<string, string>> DanmakuGroups(IEnumerable<string> copies)
        => copies.GroupBy(DanmakuKey, StringComparer.OrdinalIgnoreCase);

    internal string[] DanmakuDeletionPaths(IEnumerable<string> copies, string selected)
        => DanmakuGroups(copies).FirstOrDefault(group => group.Contains(selected, StringComparer.OrdinalIgnoreCase))?.ToArray() ?? [];

    internal string? FindSubtitle(string video, IEnumerable<string> subtitles)
    {
        var stem = Path.GetFileNameWithoutExtension(video);
        return subtitles.Where(path => Matches(video, false, path, true))
            .OrderByDescending(path => string.Equals(DownloadFileName.SubtitleStem(path), stem, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => string.Equals(DownloadFileName.SubtitleStem(path), DownloadFileName.Stem(video), StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    internal bool Matches(string first, bool firstSubtitle, string second, bool secondSubtitle)
        => string.Equals(Path.GetDirectoryName(first), Path.GetDirectoryName(second), StringComparison.OrdinalIgnoreCase)
            && string.Equals(Key(first, firstSubtitle), Key(second, secondSubtitle), StringComparison.OrdinalIgnoreCase);
}
