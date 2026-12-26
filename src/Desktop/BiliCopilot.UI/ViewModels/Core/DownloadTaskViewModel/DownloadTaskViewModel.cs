// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Models;
using System.Collections.ObjectModel;
using static BiliCopilot.UI.Toolkits.DownloadFileName;
using Launcher = Windows.System.Launcher;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 单条下载记录及其操作.
/// </summary>
public sealed partial class DownloadTaskViewModel : ObservableObject
{
    internal DownloadMetadataRequest? MetadataRequestedBy { get; set; }

    private readonly string _folder;
    private readonly Action<int>? _changeActiveCount;
    private readonly Action<DownloadTaskViewModel> _remove;
    private readonly ILogger _logger;
    private readonly Action<DownloadTaskViewModel> _onCompleted;
    private readonly Action _saveHistory;
    private readonly Func<IReadOnlyList<string>, DownloadPlaybackFile[]> _resolveMedia;
    private readonly DownloadKind _downloadKind;
    private string[] _paths = [];
    private readonly HashSet<string> _ownedDanmaku = new(StringComparer.OrdinalIgnoreCase);
    private Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>>? _run;
    private CancellationTokenSource? _cancellation;

    internal DownloadTaskViewModel(string title, Uri? cover, string? author, string detail, string folder, Action<int>? changeActiveCount,
        Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>>? run,
        Action<DownloadTaskViewModel> remove, Action<DownloadTaskViewModel> onCompleted, Action saveHistory, Func<IReadOnlyList<string>, DownloadPlaybackFile[]> resolveMedia, ILogger logger, DownloadKind downloadKind = DownloadKind.Video)
    {
        Title = title;
        Cover = cover;
        Author = author;
        Detail = detail;
        _folder = folder;
        _changeActiveCount = changeActiveCount;
        _run = run;
        _remove = remove;
        _onCompleted = onCompleted;
        _saveHistory = saveHistory;
        _resolveMedia = resolveMedia;
        _logger = logger;
        _downloadKind = downloadKind;
    }

    [ObservableProperty]
    public partial string Title { get; set; }

    public string Detail { get; }

    public string? QualityLabel
    {
        get
        {
            var parts = Detail.Split(" · ", 2);
            return parts.Length == 2 ? parts[1] : null;
        }
    }

    /// <summary>
    /// 行内紧凑标签：有清晰度时只显示清晰度（如「1080P 高清」），否则显示内容类型（如「视频」）.
    /// </summary>
    public string DetailLabel => QualityLabel ?? Detail;

    [ObservableProperty]
    public partial bool IsLocalFileMissing { get; set; }

    private string? _groupKey;

    internal string? SourceUrl { get; set; }

    internal string? WorkingDirectory { get; set; }

    internal string? GroupKey
    {
        get => _groupKey ?? Files.FirstOrDefault()?.GroupKey;
        set
        {
            if (SetProperty(ref _groupKey, value))
            {
                OnPropertyChanged(nameof(ContentLabel));
                OnPropertyChanged(nameof(HasVideoMenuActions));
            }
        }
    }

    internal bool HasOutputs => _paths.Length > 0;

    internal bool ContainsOutputs(DownloadTaskViewModel other)
        => other._paths.All(path => _paths.Contains(path, StringComparer.OrdinalIgnoreCase));

    internal bool BelongsToSameVideo(DownloadTaskViewModel other)
    {
        if (GroupKey is { } key && other.GroupKey is { } otherKey)
        {
            return key == otherKey;
        }

        if (ContainsOutputs(other) || other.ContainsOutputs(this))
        {
            return true;
        }

        // Older auxiliary-only entries did not store the video ID.
        if (!string.Equals(_folder, other._folder, StringComparison.OrdinalIgnoreCase))
            return false;

        var artifacts = new DownloadArtifactIndex(_paths.Concat(other._paths), Files.Concat(other.Files));
        return _paths.Any(path => other._paths.Any(candidate =>
            artifacts.Matches(path, IsSubtitleFile(path), candidate, IsSubtitleFile(candidate))));
    }

    internal void AddOutputs(DownloadTaskViewModel other, bool deferInspection = false)
    {
        GroupKey ??= other.GroupKey;
        PgcType ??= other.PgcType;
        if (DisplayCover is null)
            Cover = other.DisplayCover ?? Cover;
        Author ??= other.Author;
        _paths = _paths.Union(other._paths, StringComparer.OrdinalIgnoreCase).ToArray();
        _ownedDanmaku.UnionWith(other._ownedDanmaku);
        foreach (var file in other.Files)
        {
            var current = Files.FirstOrDefault(item => string.Equals(item.Path, file.Path, StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                Files.Add(file);
                MetadataRequestedBy = null;
            }
            else
            {
                var merged = current.MergeMetadata(file);
                if (merged != current)
                    Files[Files.IndexOf(current)] = merged;
            }
        }

        UpdateOutputs(deferInspection);
    }

    internal int RemoveMissingOutputs()
    {
        var previousCount = _paths.Length;
        _paths = _paths.Where(File.Exists).ToArray();
        foreach (var file in Files.Where(file => !_paths.Contains(file.Path, StringComparer.OrdinalIgnoreCase)).ToArray())
        {
            Files.Remove(file);
        }

        UpdateOutputs();
        return previousCount - _paths.Length;
    }

    internal IEnumerable<string> GetOutputs(DownloadOutputKind kind)
    {
        if (kind == DownloadOutputKind.Danmaku)
        {
            return _artifacts.DanmakuGroups(_artifacts.DanmakuCopies)
                .Select(group => group.MaxBy(File.GetLastWriteTimeUtc)!)
                .Concat(_artifacts.ReadOnlyDanmaku)
                .OrderBy(DownloadFileName.Order).ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
        }

        // 文件管理的用户意图是「找第几集」，必须按分P序号排列；
        // 字母序会把补档/分批下载的历史打乱成 P01,P02,P10… 之外的随机观感.
        return _paths.Where(path => GetOutputKind(path) == kind)
            .OrderBy(DownloadFileName.Order).ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
    }

    internal bool IsCollection => GroupKey is { } key
        && (key.StartsWith("ss:", StringComparison.Ordinal) || key.StartsWith("ugc:", StringComparison.Ordinal));

    internal bool UpdateOriginalTitles(Func<DownloadPlaybackFile, string?> resolve)
        => UpdateMediaIdentity(file => resolve(file) is { Length: > 0 } title
            ? file with { OriginalTitle = title }
            : file);

    internal bool UpdateMediaIdentity(Func<DownloadPlaybackFile, DownloadPlaybackFile> resolve)
    {
        var changed = false;
        for (var i = 0; i < Files.Count; i++)
        {
            var file = Files[i];
            var updated = resolve(file);
            if (file != updated)
            {
                Files[i] = updated;
                changed = true;
            }
        }

        return changed;
    }

    internal IReadOnlyList<DownloadedEpisode> GetEpisodes()
    {
        return _paths
            .Where(path => GetOutputKind(path) is not null)
            .GroupBy(EpisodeKey, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var paths = group.ToArray();
                var primary = paths.OrderBy(path => GetOutputKind(path)).ThenByDescending(QualityRank).First();
                var videos = paths.Where(path => GetOutputKind(path) == DownloadOutputKind.Video).ToArray();
                var best = videos.Where(File.Exists).MaxBy(QualityRank);
                var downloaded = Files.FirstOrDefault(file => string.Equals(file.Path, best, StringComparison.OrdinalIgnoreCase));
                var source = downloaded ?? Files.FirstOrDefault(file => paths.Contains(file.Path, StringComparer.OrdinalIgnoreCase));
                var labels = GetTypeLabels(
                    videos.Length > 0,
                    paths.Any(path => GetOutputKind(path) == DownloadOutputKind.Audio),
                    paths.Any(path => _mediaInfo.GetValueOrDefault(path).HasSubtitles
                        || IsSubtitleFile(path)),
                    paths.Any(path => GetOutputKind(path) == DownloadOutputKind.Danmaku),
                    paths.Any(path => GetOutputKind(path) == DownloadOutputKind.Cover));
                return new DownloadedEpisode(group.Key, GetMediaTitle(primary), primary, GetFileCover(best ?? primary, includeVideoMetadata: true), paths,
                    labels, downloaded?.Quality, videos.Length > 0 && best is null, source,
                    downloaded is null ? null : GetDanmakuAction(downloaded));
            })
            .OrderBy(episode => DownloadFileName.Order(episode.Path)).ThenBy(episode => episode.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private DownloadArtifactIndex _artifacts = new([], []);

    private string EpisodeKey(string path) => _artifacts.EpisodeKey(path, IsSubtitleFile(path));

    internal string GetMediaTitle(string path)
    {
        var original = IsCollection ? Files.FirstOrDefault(file => ShareArtifactName(file.Path, path))?.OriginalTitle : null;
        var titlePath = IsSubtitleFile(path)
            ? _paths.FirstOrDefault(output => IsMedia(output) && ShareArtifactName(output, path)) ?? path
            : path;
        return DownloadFileName.Title(titlePath, Title, string.IsNullOrEmpty(original) ? null : original);
    }

    internal IEnumerable<string> GetDownloadFiles() => _artifacts.Paths;

    internal bool CanDeleteOutput(string path) => _artifacts.Paths.Contains(path, StringComparer.OrdinalIgnoreCase);

    internal IEnumerable<string> GetEpisodeFiles(DownloadedEpisode episode)
        => _artifacts.EpisodeFiles(episode.Paths, episode.Key);

    internal void ForgetDeletedFiles(HashSet<string> deleted, bool detachReadOnly, DownloadedEpisode? episode)
    {
        // 从选中的记录解除只读 XML 的关联，不将其送入磁盘删除清单。
        bool Forget(string path) => deleted.Contains(path) || (detachReadOnly && _artifacts.ReadOnlyDanmaku.Contains(path)
            && (episode is null || (episode.Paths.Contains(path, StringComparer.OrdinalIgnoreCase)
                && string.Equals(EpisodeKey(path), episode.Key, StringComparison.OrdinalIgnoreCase))));

        if (!_paths.Any(Forget))
            return;

        _paths = _paths.Where(path => !Forget(path)).ToArray();
        foreach (var file in Files.Where(file => deleted.Contains(file.Path)).ToArray())
        {
            Files.Remove(file);
        }

        UpdateOutputs();
    }

    internal void DeleteOutput(string path)
    {
        foreach (var item in _artifacts.DeletionPaths(path))
        {
            File.Delete(item);
            _paths = _paths.Where(candidate => !string.Equals(candidate, item, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)) is { } media)
        {
            Files.Remove(media);
        }

        UpdateOutputs();
    }

    internal async Task OpenOutputAsync(string path, DownloadOutputKind kind)
    {
        if (kind == DownloadOutputKind.Video && Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)) is { } file)
        {
            await PlayVersionAsync(file);
        }
        else if (kind is DownloadOutputKind.Video or DownloadOutputKind.Audio)
        {
            await InspectMediaAsync();
            await PlayLocalAsync(CreateLocalSnapshot(path));
        }
        else
        {
            await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
        }
    }

    private static DownloadOutputKind? GetOutputKind(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => DownloadOutputKind.Video,
        ".m4a" or ".mp3" or ".flac" => DownloadOutputKind.Audio,
        ".xml" => DownloadOutputKind.Danmaku,
        ".jpg" or ".jpeg" or ".png" or ".webp" => DownloadOutputKind.Cover,
        ".srt" or ".vtt" => DownloadOutputKind.Subtitle,
        ".ass" when IsSubtitleFile(path) => DownloadOutputKind.Subtitle,
        _ => null,
    };

    private bool ShareArtifactName(string first, string second)
        => _artifacts.Matches(first, IsSubtitleFile(first), second, IsSubtitleFile(second));

    [ObservableProperty]
    public partial bool HasEmbeddedSubtitles { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayCover), nameof(VideoCover))]
    public partial Uri? Cover { get; set; }

    public Uri? DisplayCover => Cover is { IsAbsoluteUri: true } cover
        && Path.GetFileName(cover.AbsolutePath).StartsWith("transparent.png", StringComparison.OrdinalIgnoreCase)
        ? null
        : Cover;

    private Uri? _localCover;

    public Uri? VideoCover => _localCover ?? DisplayCover;

    internal Uri? GetFileCover(string path, bool includeVideoMetadata = false)
    {
        var embedded = _mediaInfo.GetValueOrDefault(path);
        if (embedded.Cover is not null && (!IsCollection || !_sharedEmbeddedCovers.Contains(embedded.Fingerprint!)))
            return embedded.Cover;

        var coverPath = GetOutputs(DownloadOutputKind.Cover)
            .FirstOrDefault(cover => ShareArtifactName(path, cover) && File.Exists(cover));
        if (coverPath is not null)
            return new Uri(coverPath);

        var file = Files.FirstOrDefault(file => ShareArtifactName(path, file.Path));
        if (file is not null && GlobalDependencies.Accounts.Current?.Get<DownloadEngine>().FindCachedCover(file.VideoId, file.PartId) is { } cachedCover)
            return cachedCover;

        return embedded.Cover ?? (includeVideoMetadata ? DisplayCover : null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContentLabel))]
    public partial EntertainmentType? PgcType { get; set; }

    public string? ContentLabel => PgcType switch
    {
        EntertainmentType.Anime => ResourceToolkit.GetLocalizedString(StringNames.Bangumi),
        EntertainmentType.TV => ResourceToolkit.GetLocalizedString(StringNames.TV),
        _ when GroupKey?.StartsWith("ugc:", StringComparison.Ordinal) == true => ResourceToolkit.GetLocalizedString(StringNames.UgcSeason),
        _ => null,
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string? Author { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string? StorageText { get; private set; }

    public string? CardSecondaryText => IsComplete ? ComposeCompletedSecondaryText() : Status;

    private string? ComposeCompletedSecondaryText()
    {
        // 下载库卡片的副标题承担「管理信息」职责：体积与集数是清理空间、
        // 找补档的核心依据，不能只留个 UP 主名字.
        var author = DanmakuStatus ?? Author;
        return (author, StorageText) switch
        {
            (null, null) => null,
            ({ } a, null) => a,
            (null, { } s) => s,
            ({ } a, { } s) => $"{a} · {s}",
        };
    }

    public ObservableCollection<DownloadPlaybackFile> Files { get; } = [];

    private DownloadPlaybackFile? BestVideo => Files.Where(file => GetOutputKind(file.Path) == DownloadOutputKind.Video && File.Exists(file.Path)).OrderByDescending(file => QualityRank(file.Path)).FirstOrDefault();

    public bool CanPlay => Files.Count > 0;

    public bool HasVideoMenuActions => CanPlay && !IsCollection;

    private static int QualityRank(string path)
        => int.TryParse(DownloadFileName.FormatSuffix().Match(Path.GetFileNameWithoutExtension(path)).Groups[1].Value, out var quality)
            ? quality
            : 0;

    [ObservableProperty]
    public partial bool HasAudioOutput { get; set; }

    [ObservableProperty]
    public partial bool HasCoverOutput { get; set; }

    [ObservableProperty]
    public partial bool HasDanmakuOutput { get; set; }

    [ObservableProperty]
    public partial bool HasVideoOutput { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<string> TypeLabels { get; set; } = new List<string>();

    [ObservableProperty]
    public partial string? DisplayQuality { get; set; }

    private string? FindSubtitle(DownloadPlaybackFile file)
        => _artifacts.FindSubtitle(file.Path, _paths.Where(path => IsSubtitleFile(path) && File.Exists(path)));

    private readonly Dictionary<string, (Uri? Cover, string? Fingerprint, bool HasSubtitles)> _mediaInfo = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _sharedEmbeddedCovers = [];
    private Task? _mediaInspection;
    private bool _needsInspection;

    internal Task InspectMediaAsync()
    {
        if (_mediaInspection is not null)
            return _mediaInspection;

        var paths = _paths.Where(path => GetOutputKind(path) is DownloadOutputKind.Video or DownloadOutputKind.Audio
            && !_mediaInfo.ContainsKey(path)).ToArray();
        return paths.Length == 0 && !_needsInspection ? Task.CompletedTask : _mediaInspection = InspectPendingMediaAsync(paths);
    }

    private async Task InspectPendingMediaAsync(string[] paths)
    {
        var outputs = _paths;
        var result = await Task.Run(() => (Sizes: ReadFileSizes(outputs),
            Metadata: paths.Select(path => (Path: path, Artwork: Mp4EmbeddedCover.Read(path),
                HasSubtitles: Mp4SubtitleTracks.ContainsSubtitles(path))).ToArray()));
        foreach (var media in result.Metadata)
        {
            _mediaInfo[media.Path] = (media.Artwork.Cover, media.Artwork.Fingerprint, media.HasSubtitles);
        }

        _mediaInspection = null;
        UpdateOutputs(sizes: ReferenceEquals(outputs, _paths) ? result.Sizes : null);
        await InspectMediaAsync();
    }

    private void UpdateSharedEmbeddedCovers()
    {
        _sharedEmbeddedCovers = _paths
            .Where(path => _mediaInfo.GetValueOrDefault(path).Fingerprint is not null)
            .GroupBy(path => _mediaInfo[path].Fingerprint!)
            .Where(group => group.Select(EpisodeKey).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.Key)
            .ToHashSet();
    }

    private void UpdateOutputs(bool deferInspection = false, Dictionary<string, long>? sizes = null)
    {
        _ownedDanmaku.IntersectWith(_paths);
        _artifacts = new DownloadArtifactIndex(_paths, Files, _ownedDanmaku);
        if (IsCollection)
            UpdateSharedEmbeddedCovers();

        // 首次构建列表只用历史元数据，文件大小和封面随下载页的媒体检查一起在后台读取。
        _needsInspection = deferInspection;
        if (!deferInspection)
            sizes ??= ReadFileSizes(_paths);

        StorageText = sizes is { Count: > 0 } ? ComputeStorageText(sizes) : null;
        HasVideoOutput = GetOutputs(DownloadOutputKind.Video).Any();
        HasAudioOutput = GetOutputs(DownloadOutputKind.Audio).Any();
        HasCoverOutput = GetOutputs(DownloadOutputKind.Cover).Any();
        var cover = sizes is null ? null : GetOutputs(DownloadOutputKind.Cover).FirstOrDefault(sizes.ContainsKey);
        _localCover = Uri.TryCreate(cover, UriKind.Absolute, out var uri) ? uri : null;
        OnPropertyChanged(nameof(VideoCover));
        HasDanmakuOutput = _ownedDanmaku.Count > 0 || _artifacts.ReadOnlyDanmaku.Count > 0;
        HasEmbeddedSubtitles = _paths.Any(path => IsSubtitleFile(path) || _mediaInfo.GetValueOrDefault(path).HasSubtitles);
        var best = Files.Where(file => GetOutputKind(file.Path) == DownloadOutputKind.Video && sizes?.ContainsKey(file.Path) != false)
            .MaxBy(file => QualityRank(file.Path));
        _hasManagedDanmaku = best is not null && _artifacts.DanmakuCopies.Any(path =>
            sizes?.ContainsKey(path) != false && ShareArtifactName(path, best.Path));
        // 合集内各集清晰度不一致时，展示其中一集的清晰度有误导性，改由「合集」标签承担身份说明.
        var mixedQualities = Files.Where(file => file.Quality is not null)
            .Select(file => file.Quality).Distinct().Skip(1).Any();
        DisplayQuality = IsCollection && mixedQualities ? null : best?.Quality;
        IsLocalFileMissing = sizes is not null && CanPlay && !Files.Any(file => sizes.ContainsKey(file.Path));
        TypeLabels = GetTypeLabels(HasVideoOutput, HasAudioOutput, HasEmbeddedSubtitles, HasDanmakuOutput, HasCoverOutput);
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(HasVideoMenuActions));
        OnPropertyChanged(nameof(DanmakuAction));
    }

    private Dictionary<string, long> ReadFileSizes(string[] paths)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                    sizes[path] = info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _logger.LogDebug(ex, "读取下载文件大小失败");
            }
        }

        return sizes;
    }

    private string ComputeStorageText(Dictionary<string, long> sizes)
    {
        var sizeText = sizes.Values.Sum().FormatByteSize();
        // 字幕、封面等附件可能与视频不同名，不参与分集身份判定。
        var videos = sizes.Keys.Where(path => GetOutputKind(path) == DownloadOutputKind.Video).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (DownloadPlaybackFile.SingleNumber(Files, videos) is { } number)
            return $"P{number} · {sizeText}";

        // 统计体积时只需分集标识，避免在后台恢复历史时为每一集读取封面和账号服务。
        var episodeCount = (videos.Count == 0 ? _paths.Where(path => GetOutputKind(path) is not null) : videos)
            .Select(EpisodeKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return episodeCount > 1
            ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadEpisodeCountWithSize), episodeCount, sizeText)
            : sizeText;
    }

    private static IReadOnlyList<string> GetTypeLabels(bool video, bool audio, bool subtitles, bool danmaku, bool cover)
    {
        var types = new List<string>();
        if (video) types.Add(ResourceToolkit.GetLocalizedString(StringNames.Video));
        if (audio) types.Add(ResourceToolkit.GetLocalizedString(StringNames.Audio));
        if (subtitles) types.Add(ResourceToolkit.GetLocalizedString(StringNames.Subtitle));
        if (danmaku) types.Add(ResourceToolkit.GetLocalizedString(StringNames.Danmaku));
        if (cover) types.Add(ResourceToolkit.GetLocalizedString(StringNames.DownloadCoverTag));
        return types;
    }


    [ObservableProperty]
    public partial bool? IsSelected { get; set; } = false;

    [ObservableProperty]
    public partial bool IsSelectionVisible { get; set; }

    [ObservableProperty]
    public partial bool IsUpdatingDanmaku { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string? DanmakuStatus { get; set; }

    [ObservableProperty]
    public partial bool IsDanmakuProgressIndeterminate { get; set; }

    [ObservableProperty]
    public partial double DanmakuProgress { get; set; }

    private bool _hasManagedDanmaku;

    public string DanmakuAction => ResourceToolkit.GetLocalizedString(
        _hasManagedDanmaku ? StringNames.DownloadRefreshDanmaku : StringNames.DownloadFetchDanmaku);

    private string GetDanmakuAction(DownloadPlaybackFile? file) => ResourceToolkit.GetLocalizedString(
        file is not null && _artifacts.FindOwnedDanmaku(file.Path) is not null
            ? StringNames.DownloadRefreshDanmaku : StringNames.DownloadFetchDanmaku);

    internal void Complete(IReadOnlyList<string> paths, bool grouped = false, bool deferInspection = false, string[]? ownedDanmaku = null)
    {
        _paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _ownedDanmaku.UnionWith((ownedDanmaku ?? _paths).Where(IsDanmaku));
        // 删除等待项会缩小批次。仅按完成缓存与媒体索引共同确认的路径和 CID 保存原分集号。
        var numbers = new Dictionary<string, (string Cid, int Index)>(StringComparer.OrdinalIgnoreCase);
        if (_multiPartBatch && PartControl is not null)
        {
            foreach (var row in Parts.Where(row => row.IsSuccessful))
            {
                if (GetCompletedVideo(row.Index) is { } video)
                    numbers[video.Path] = (video.Cid, row.Index);
            }
        }

        foreach (var file in _resolveMedia(_paths))
        {
            var quality = file.Quality ?? (grouped || GetOutputKind(file.Path) != DownloadOutputKind.Video ? null : QualityLabel);
            if (quality is null && DownloadFileName.FormatSuffix().Match(Path.GetFileNameWithoutExtension(file.Path)).Groups[1] is { Success: true } number)
            {
                BBDownT.Core.Config.qualitys.TryGetValue(number.Value, out quality);
            }

            Files.Add(file.WithPartNumber(numbers) with { Quality = quality });
        }

        GroupKey ??= Files.FirstOrDefault()?.GroupKey;
        UpdateOutputs(deferInspection);
        Progress = 100;
        _run = null;
        IsComplete = true;
        Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCompleted);
    }

    internal DownloadHistoryEntry GetHistoryEntry()
        => new(Title, Cover, Author, Detail, _folder, _paths, Files.ToArray(), GroupKey, PgcType, [.. _ownedDanmaku]);

    [RelayCommand]
    private async Task PlayAsync()
    {
        if (IsSelectionVisible)
        {
            IsSelected = IsSelected != true;
            return;
        }

        await PlayOutputsAsync(_paths);
    }

    internal async Task PlayOutputsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Where(path => GetOutputKind(path) == DownloadOutputKind.Video && File.Exists(path)).MaxBy(QualityRank) is { } video)
        {
            if (!IsCollection)
                IsLocalFileMissing = false;
            await OpenOutputAsync(video, DownloadOutputKind.Video);
        }
        else if (paths.FirstOrDefault(path => GetOutputKind(path) == DownloadOutputKind.Audio && File.Exists(path)) is { } audio)
        {
            await OpenOutputAsync(audio, DownloadOutputKind.Audio);
        }
        else if (Files.FirstOrDefault(file => paths.Contains(file.Path, StringComparer.OrdinalIgnoreCase)) is { } missing)
        {
            if (!IsCollection)
                IsLocalFileMissing = true;
            missing.CheckAvailable();
        }
    }

    internal async Task PlayVersionAsync(DownloadPlaybackFile file)
    {
        if (!file.CheckAvailable())
            return;

        await InspectMediaAsync();
        await PlayLocalAsync(CreateLocalVideoSnapshot(file));
    }

    private MediaSnapshot CreateLocalVideoSnapshot(DownloadPlaybackFile file)
    {
        var versions = Files.Where(candidate => candidate.VideoId == file.VideoId
            && candidate.PartId == file.PartId && candidate.EpisodeId == file.EpisodeId
            && GetOutputKind(candidate.Path) == DownloadOutputKind.Video && File.Exists(candidate.Path))
            .Select(candidate => new DownloadedPlaybackVersion(candidate.Path, GetMediaTitle(candidate.Path),
                candidate.VersionLabel, _artifacts.FindPlaybackDanmaku(candidate.Path), FindSubtitle(candidate)))
            .ToArray();
        return new MediaSnapshot(file.Path, GetMediaTitle(file.Path))
        {
            LocalCover = GetFileCover(file.Path),
            LocalDanmakuPath = _artifacts.FindPlaybackDanmaku(file.Path),
            LocalSubtitlePath = FindSubtitle(file),
            LocalVersions = versions,
        };
    }

    private MediaSnapshot CreateLocalSnapshot(string path)
        => new(path, GetMediaTitle(path))
        {
            LocalCover = GetFileCover(path),
        };

    private async Task PlayLocalAsync(MediaSnapshot snapshot)
    {
        if (IsCollection)
        {
            var videos = GetOutputs(DownloadOutputKind.Video).Where(File.Exists)
                .Select(path => Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase))
                    ?? new DownloadPlaybackFile(path, Path.GetFileNameWithoutExtension(path), path, string.Empty))
                .GroupBy(file => (file.VideoId, file.PartId, file.EpisodeId))
                .Select(group => group.OrderByDescending(file => QualityRank(file.Path)).First())
                .OrderBy(file => DownloadFileName.Order(file.Path)).ThenBy(file => Path.GetFileName(file.Path), StringComparer.OrdinalIgnoreCase)
                .Select(CreateLocalVideoSnapshot);
            var audio = GetOutputs(DownloadOutputKind.Audio).Where(File.Exists)
                .OrderBy(DownloadFileName.Order).ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(CreateLocalSnapshot);
            snapshot.Playlist = [.. videos, .. audio];
        }

        await this.Get<AppViewModel>().OpenPlayerCommand.ExecuteAsync(snapshot);
    }

    [RelayCommand]
    private Task PlayOnlineAsync() => (BestVideo ?? Files.FirstOrDefault())?.PlayOnlineAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task FetchDanmakuAsync() => BestVideo is { } file ? RefreshDanmakuAsync(new[] { file }) : Task.CompletedTask;

    internal async Task RefreshDanmakuAsync(DownloadPlaybackFile[] files)
    {
        files = files.DistinctBy(file => (file.VideoId, file.PartId)).ToArray();
        if (IsUpdatingDanmaku || files.Length == 0)
        {
            return;
        }

        IsUpdatingDanmaku = true;
        try
        {
            var failed = false;
            var completed = 0;
            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                var activeText = ResourceToolkit.GetLocalizedString(_artifacts.FindOwnedDanmaku(file.Path) is not null
                    ? StringNames.DownloadDanmakuUpdating : StringNames.DownloadDanmakuFetching);
                if (files.Length > 1)
                {
                    activeText = $"{activeText} ({index + 1}/{files.Length})";
                }

                DanmakuStatus = activeText;
                IsDanmakuProgressIndeterminate = true;
                DanmakuProgress = 0;
                if (!file.CheckAvailable())
                {
                    failed = true;
                    continue;
                }

                try
                {
                    var danmakuPath = await DownloadedDanmaku.RefreshAsync(file.Path, file.PartId, _artifacts, (received, length) =>
                    {
                        IsDanmakuProgressIndeterminate = length is not > 0;
                        DanmakuProgress = length is > 0 ? Math.Min(100, 100d * received / length.Value) : 0;
                        DanmakuStatus = $"{activeText} · {received.FormatByteSize()}";
                    });
                    _paths = _paths.Union(new[] { danmakuPath }, StringComparer.OrdinalIgnoreCase).ToArray();
                    _ownedDanmaku.Add(danmakuPath);
                    completed++;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or System.Xml.XmlException or OperationCanceledException)
                {
                    failed = true;
                    _logger.LogWarning(ex, "更新缓存弹幕失败");
                }
            }

            UpdateOutputs();
            _saveHistory();
            var message = ResourceToolkit.GetLocalizedString(failed
                ? StringNames.DownloadDanmakuFailed : StringNames.DownloadDanmakuCompleted);
            if (files.Length > 1)
            {
                message = $"{message} ({completed}/{files.Length})";
            }

            this.Get<AppViewModel>().ShowTipCommand.Execute((message,
                failed ? Richasy.WinUIKernel.Share.Base.InfoType.Warning : Richasy.WinUIKernel.Share.Base.InfoType.Information));
        }
        finally
        {
            DanmakuStatus = null;
            IsUpdatingDanmaku = false;
        }
    }

    [RelayCommand]
    private void Remove() => _remove(this);

    [RelayCommand]
    private Task OpenFolderAsync() => OpenOutputFolderAsync(_paths, episode: false);

    internal async Task OpenOutputFolderAsync(IEnumerable<string> paths, bool episode = true)
    {
        var output = paths.Where(path => GetOutputKind(path) is not null).OrderBy(GetOutputKind).FirstOrDefault(File.Exists);
        var folder = DownloadFileName.Folder(output, episode);
        _ = await Launcher.LaunchFolderPathAsync(folder ?? _folder);
    }
}
