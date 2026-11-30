// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BBDownT.Core.Util;
using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Humanizer;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Launcher = Windows.System.Launcher;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 管理下载任务和已完成的下载记录.
/// </summary>
public sealed partial class DownloadPageViewModel : ObservableObject
{
    private readonly ILogger<DownloadPageViewModel> _logger;
    private readonly string _historyPath;

    public DownloadPageViewModel(ILogger<DownloadPageViewModel> logger)
    {
        _logger = logger;
        var directory = Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "Downloads");
        _historyPath = Path.Combine(directory, "history.json");
        LoadHistory();
    }

    private readonly ObservableCollection<DownloadTaskViewModel> _completedTasks = [];
    private readonly ObservableCollection<DownloadTaskViewModel> _pendingTasks = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveDownloads))]
    public partial int ActiveDownloadCount { get; private set; }

    public bool HasActiveDownloads => ActiveDownloadCount > 0;

    internal void ChangeActiveDownloadCount(int delta) => ActiveDownloadCount += delta;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleTasks), nameof(IsEmpty), nameof(EmptyDescription))]
    public partial bool ShowCompleted { get; set; } = true;

    public ObservableCollection<DownloadTaskViewModel> VisibleTasks => ShowCompleted ? _completedTasks : _pendingTasks;

    [ObservableProperty]
    public partial bool IsSelecting { get; set; }

    partial void OnIsSelectingChanged(bool value)
    {
        foreach (var task in _completedTasks.Concat(_pendingTasks))
        {
            task.IsSelected = false;
            task.IsSelectionVisible = value;
        }
    }

    partial void OnShowCompletedChanged(bool value) => IsSelecting = false;

    [RelayCommand]
    private void ToggleSelection() => IsSelecting = !IsSelecting;

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var task in VisibleTasks)
        {
            task.IsSelected = true;
        }
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var selected = VisibleTasks.Where(task => task.IsSelected == true && task.CanRemove && !task.IsUpdatingDanmaku).ToArray();
        foreach (var task in selected)
        {
            if (ShowCompleted || task.DeleteWorkspace())
            {
                VisibleTasks.Remove(task);
            }
        }

        if (ShowCompleted && selected.Length > 0)
        {
            SaveHistory();
        }

        OnPropertyChanged(nameof(IsEmpty));
        IsSelecting = false;
    }

    [RelayCommand]
    private async Task RefreshSelectedDanmakuAsync()
    {
        foreach (var task in VisibleTasks.Where(task => task.IsSelected == true && task.IsComplete).ToArray())
        {
            await task.RefreshDanmakuAsync(task.Files.ToArray());
        }
    }

    public bool IsEmpty => VisibleTasks.Count == 0;

    public string EmptyDescription => ResourceToolkit.GetLocalizedString(ShowCompleted ? StringNames.DownloadCompletedEmpty : StringNames.DownloadTaskEmpty);

    internal DownloadTaskViewModel AddTask(string title, Uri? cover, string? author, DownloadRequest request, string? groupKey, string? quality, IReadOnlyDictionary<string, string>? episodes, EntertainmentType? pgcType,
        Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>> run)
    {
        var kind = ResourceToolkit.GetLocalizedString(request.Kind switch
        {
            DownloadKind.Audio => StringNames.Audio,
            DownloadKind.Cover => StringNames.DownloadCoverTag,
            DownloadKind.Danmaku => StringNames.Danmaku,
            DownloadKind.Subtitles => StringNames.Subtitle,
            _ => StringNames.Video,
        });
        var task = new DownloadTaskViewModel(title, cover, author, quality is null ? kind : $"{kind} · {quality}",
            request.OutputDirectory, ChangeActiveDownloadCount, run, Remove, OnTaskCompleted, SaveHistory, paths => ReadMedia(paths, episodes), _logger);
        task.GroupKey = groupKey;
        task.PgcType = pgcType;
        task.SourceUrl = request.Url;
        task.WorkingDirectory = request.WorkingDirectory;
        // 数组在 NativeAOT 下无法封送到 ItemsSource，必须用 List。
        task.TypeLabels = new List<string> { kind };
        task.DisplayQuality = quality;
        task.IsSelectionVisible = IsSelecting;
        _pendingTasks.Insert(0, task);
        OnPropertyChanged(nameof(IsEmpty));
        return task;
    }

    internal DownloadTaskViewModel? FindActiveDownload(string videoUrl, string? batchUrl = null)
        => _pendingTasks.FirstOrDefault(task => (task.IsRunning || task.IsPaused)
            && (task.SourceUrl == videoUrl || (batchUrl is not null && task.SourceUrl == batchUrl)));

    private void Remove(DownloadTaskViewModel task)
    {
        if (_completedTasks.Remove(task))
        {
            SaveHistory();
        }
        else if (task.CanRemove && task.DeleteWorkspace())
        {
            _pendingTasks.Remove(task);
        }

        OnPropertyChanged(nameof(IsEmpty));
    }

    private void OnTaskCompleted(DownloadTaskViewModel task)
    {
        _pendingTasks.Remove(task);
        task.IsSelected = false;
        var existing = _completedTasks.FirstOrDefault(task.BelongsToSameVideo);
        if (existing is null)
        {
            _completedTasks.Insert(0, task);
            existing = task;
        }
        else
        {
            var alreadySaved = existing.ContainsOutputs(task);
            existing.AddOutputs(task);
            _completedTasks.Move(_completedTasks.IndexOf(existing), 0);
            if (alreadySaved)
            {
                this.Get<AppViewModel>().ShowTipCommand.Execute(
                    (ResourceToolkit.GetLocalizedString(StringNames.DownloadAlreadySaved), Richasy.WinUIKernel.Share.Base.InfoType.Information));
            }
        }

        OnPropertyChanged(nameof(IsEmpty));
        _ = existing.InspectMediaAsync();
        SaveHistory();
        if (existing.VideoCover is null)
            _ = LoadDownloadMetadataAsync();
    }

    private void LoadHistory()
    {
        try
        {
            var mediaIndex = ReadMediaIndex().ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
            if (File.Exists(_historyPath))
            {
                var history = JsonSerializer.Deserialize(File.ReadAllBytes(_historyPath), DownloadHistoryJsonContext.Default.DownloadHistoryEntryArray);
                if (history is not null)
                {
                    // Restore identified videos first so older auxiliary records can join them by filename.
                    foreach (var entry in history.OrderByDescending(entry => entry.GroupKey is not null
                        || entry.Media is { Length: > 0 } || entry.Paths.Any(path => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))))
                    {
                        Restore(entry, mediaIndex);
                    }
                }

                return;
            }

            // 旧版本只保留了混流成品的路径索引。
            foreach (var file in mediaIndex.Values.Where(file => File.Exists(file.Path)))
            {
                Restore(new(file.Title, null, null, ResourceToolkit.GetLocalizedString(StringNames.DownloadVideo),
                    Path.GetDirectoryName(file.Path)!, [file.Path], [file]), mediaIndex);
            }

            SaveHistory();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(ex, "读取下载记录失败");
        }
    }

    private void Restore(DownloadHistoryEntry entry, IReadOnlyDictionary<string, DownloadPlaybackFile> mediaIndex)
    {
        var task = new DownloadTaskViewModel(entry.Title, entry.Cover, entry.Author, entry.Detail, entry.Folder,
            null, null, Remove, OnTaskCompleted, SaveHistory, paths => (entry.Media ?? []).Concat(ReadMedia(paths, null, mediaIndex))
                .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray(), _logger);
        task.GroupKey = entry.GroupKey;
        task.PgcType = entry.PgcType;
        task.Complete(entry.Paths, entry.GroupKey is not null);
        var existing = _completedTasks.FirstOrDefault(task.BelongsToSameVideo);
        if (existing is null)
        {
            _completedTasks.Add(task);
        }
        else
        {
            existing.AddOutputs(task);
        }
    }

    [RelayCommand]
    private void CleanMissingFiles()
    {
        var removed = 0;
        var removedRecords = false;
        foreach (var task in _completedTasks.ToArray())
        {
            var count = task.RemoveMissingOutputs();
            removed += count;
            if (!task.HasOutputs)
            {
                _completedTasks.Remove(task);
                removedRecords = true;
            }
        }

        if (removed > 0 || removedRecords)
        {
            SaveHistory();
            OnPropertyChanged(nameof(IsEmpty));
        }

        this.Get<AppViewModel>().ShowTipCommand.Execute((
            string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadCleanResult), removed),
            Richasy.WinUIKernel.Share.Base.InfoType.Information));
    }

    internal void DeleteOutput(DownloadTaskViewModel task, string path)
    {
        task.DeleteOutput(path);
        if (task.HasOutputs)
        {
            SaveHistory();
        }
        else
        {
            Remove(task);
        }
    }

    internal DownloadTaskViewModel[] GetSelectedDownloads()
        => _completedTasks.Where(task => task.IsSelected == true && task.CanRemove && !task.IsUpdatingDanmaku).ToArray();

    internal int DeleteDownloadFiles(IReadOnlyList<DownloadTaskViewModel> tasks)
    {
        var selected = tasks.Where(task => _completedTasks.Contains(task) && task.CanRemove && !task.IsUpdatingDanmaku)
            .ToDictionary(task => task, task => task.GetDownloadFiles().ToArray());
        return DeleteDownloadFiles(selected.Values.SelectMany(files => files), selected);
    }

    internal int DeleteEpisodeFiles(DownloadTaskViewModel task, DownloadedEpisode episode)
        => DeleteDownloadFiles(task.GetEpisodeFiles(episode), new Dictionary<DownloadTaskViewModel, string[]>
        {
            [task] = task.GetDownloadFiles().ToArray(),
        });

    internal void RemoveEpisodeRecord(DownloadTaskViewModel task, DownloadedEpisode episode)
    {
        task.ForgetDeletedFiles(task.GetEpisodeFiles(episode).ToHashSet(StringComparer.OrdinalIgnoreCase), task.GetDownloadFiles().ToArray());
        if (!task.HasOutputs)
            _completedTasks.Remove(task);

        SaveHistory();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private int DeleteDownloadFiles(IEnumerable<string> files, IReadOnlyDictionary<DownloadTaskViewModel, string[]> selected)
    {
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
                deleted.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "删除下载文件失败");
            }
        }

        foreach (var task in _completedTasks.ToArray())
        {
            task.ForgetDeletedFiles(deleted, selected.GetValueOrDefault(task));
            if (!task.HasOutputs)
            {
                _completedTasks.Remove(task);
            }
        }

        SaveHistory();
        OnPropertyChanged(nameof(IsEmpty));
        return paths.Length - deleted.Count;
    }

    internal Task PlayVersionAsync(DownloadPlaybackFile file)
    {
        foreach (var task in _completedTasks)
        {
            var current = task.Files.FirstOrDefault(item =>
                string.Equals(item.Path, file.Path, StringComparison.OrdinalIgnoreCase));
            if (current is not null)
                return task.PlayVersionAsync(current);
        }

        return Task.CompletedTask;
    }

    internal IReadOnlyList<DownloadPlaybackFile> FindVersions(string? videoId, string? partId, string? episodeId)
        => _completedTasks.SelectMany(task => task.Files)
            .Where(file => (episodeId is not null ? file.EpisodeId == episodeId :
                videoId is not null && file.VideoId == videoId && file.PartId == partId) && Path.GetExtension(file.Path).Equals(".mp4", StringComparison.OrdinalIgnoreCase) && File.Exists(file.Path))
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal async Task InspectDownloadMediaAsync()
    {
        foreach (var task in _completedTasks.ToArray())
            await task.InspectMediaAsync();
    }

    internal async Task LoadDownloadMetadataAsync()
    {
        var player = this.Get<IPlayerService>();
        var downloader = this.Get<DownloadEngine>();
        var changed = false;
        foreach (var task in _completedTasks.ToArray())
        {
            var key = task.GroupKey;
            var missingTitles = task.Files.Any(file => file.OriginalTitle is null);
            var missingEpisodeCovers = key?.StartsWith("ss:", StringComparison.Ordinal) == true
                && task.Files.Any(file => downloader.FindCachedCover(file.VideoId, file.PartId) is null);
            if (key is null
                || (!missingTitles && task.VideoCover is not null && ((task.PgcType is not null && key.StartsWith("ss:", StringComparison.Ordinal) && !missingEpisodeCovers)
                    || key.StartsWith("ugc:", StringComparison.Ordinal)))
                || task.MetadataRequested)
            {
                continue;
            }

            task.MetadataRequested = true;
            try
            {
                if (key.StartsWith("ep:", StringComparison.Ordinal)
                    || ((task.VideoCover is null || task.PgcType is null || missingEpisodeCovers || missingTitles) && key.StartsWith("ss:", StringComparison.Ordinal)))
                {
                    var byEpisode = key.StartsWith("ep:", StringComparison.Ordinal);
                    var pgc = await player.GetPgcPageDetailAsync(byEpisode ? null : key[3..], byEpisode ? key[3..] : null);
                    task.GroupKey = $"ss:{pgc.Information.Identifier.Id}";
                    task.PgcType = pgc.Information.GetExtensionIfNotNull<EntertainmentType>(SeasonExtensionDataId.PgcType);
                    task.Title = pgc.Information.Identifier.Title;
                    task.Cover = pgc.Information.Identifier.Cover?.Uri;
                    var episodes = (pgc.Episodes ?? []).Concat(pgc.Extras?.Values.SelectMany(episodes => episodes) ?? [])
                        .ToLookup(episode => episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid)
                            .ToString(System.Globalization.CultureInfo.InvariantCulture));
                    task.UpdateMediaIdentity(file =>
                    {
                        var episode = episodes[file.PartId].FirstOrDefault();
                        return episode is null ? file : file with
                        {
                            EpisodeId = episode.Identifier.Id,
                            OriginalTitle = episode.Identifier.Title ?? file.OriginalTitle,
                        };
                    });
                    foreach (var file in task.Files.DistinctBy(file => (file.VideoId, file.PartId)).ToArray())
                    {
                        if (downloader.FindCachedCover(file.VideoId, file.PartId) is null
                            && episodes[file.PartId].FirstOrDefault()?.Identifier.Cover?.Uri is { } cover)
                            await downloader.CacheCoverAsync(file.VideoId, file.PartId, cover, CancellationToken.None);
                    }
                    changed = true;
                }
                else if (key.StartsWith("av:", StringComparison.Ordinal)
                    || ((task.VideoCover is null || missingTitles) && key.StartsWith("ugc:", StringComparison.Ordinal)))
                {
                    var videoId = key.StartsWith("av:", StringComparison.Ordinal) ? key[3..] : task.Files.FirstOrDefault()?.VideoId;
                    if (videoId is null)
                    {
                        task.MetadataRequested = false;
                        continue;
                    }

                    var video = await player.GetVideoPageDetailAsync(new MediaIdentifier(videoId, null, null));
                    var season = video.Seasons?.FirstOrDefault(item => item.Videos.Any(media => media.Identifier.Id == video.Information.Identifier.Id));
                    if (season is not null)
                    {
                        task.GroupKey = $"ugc:{season.Id}";
                        task.Title = season.Title;
                        changed = true;
                    }

                    changed |= task.UpdateOriginalTitles(file =>
                        season?.Videos.FirstOrDefault(item => item.Identifier.Id == file.VideoId)?.Identifier.Title
                        ?? (video.Information.Identifier.Id == file.VideoId ? video.Information.Identifier.Title : null));
                    if (task.DisplayCover is null)
                    {
                        task.Cover = video.Information.Identifier.Cover?.Uri;
                        task.Author ??= video.Information.Publisher.User.Name;
                        changed |= task.Cover is not null || task.Author is not null;
                    }
                }
            }
            catch (Exception ex)
            {
                task.MetadataRequested = false;
                _logger.LogDebug(ex, "加载下载记录信息失败");
            }
        }

        if (changed)
        {
            foreach (var group in _completedTasks.Where(task => task.GroupKey is not null).GroupBy(task => task.GroupKey).ToArray())
            {
                var primary = group.First();
                foreach (var duplicate in group.Skip(1))
                {
                    primary.AddOutputs(duplicate);
                    _completedTasks.Remove(duplicate);
                }
            }

            SaveHistory();
        }
    }

    private DownloadPlaybackFile[] ReadMedia(IReadOnlyList<string> paths, IReadOnlyDictionary<string, string>? episodes,
        IReadOnlyDictionary<string, DownloadPlaybackFile>? index = null)
    {
        index ??= ReadMediaIndex().ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        return paths.Where(index.ContainsKey)
            .Select(path =>
            {
                var file = index[path];
                return file with { EpisodeId = episodes?.GetValueOrDefault(file.PartId) };
            }).ToArray();
    }

    private IEnumerable<DownloadPlaybackFile> ReadMediaIndex()
    {
        var indexPath = Path.Combine(Path.GetDirectoryName(_historyPath)!, "BBDownT.outputs");
        if (!File.Exists(indexPath))
        {
            return Enumerable.Empty<DownloadPlaybackFile>();
        }

        return File.ReadLines(indexPath).Select(line => line.Split('\t', 2))
            .Where(fields => fields.Length == 2 && Path.IsPathFullyQualified(fields[1]) &&
                IsIndexedMedia(fields[1]))
            .Select(fields => (Identity: fields[0].Split(':', 2), Path: fields[1]))
            .Where(entry => entry.Identity.Length == 2)
            .Select(entry => new DownloadPlaybackFile(entry.Path, Path.GetFileNameWithoutExtension(entry.Path),
                entry.Identity[0], entry.Identity[1]))
            .Reverse()
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsIndexedMedia(string path)
        => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            || Path.GetExtension(path).Equals(".m4a", StringComparison.OrdinalIgnoreCase);

    private void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_historyPath)!);
            var entries = _completedTasks.Select(task => task.GetHistoryEntry()).ToArray();
            var temporaryPath = _historyPath + ".tmp";
            File.WriteAllBytes(temporaryPath, JsonSerializer.SerializeToUtf8Bytes(entries, DownloadHistoryJsonContext.Default.DownloadHistoryEntryArray));
            File.Move(temporaryPath, _historyPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "保存下载记录失败");
        }
    }
}

/// <summary>
/// 单条下载记录及其操作.
/// </summary>
public sealed partial class DownloadTaskViewModel : ObservableObject
{
    internal bool MetadataRequested { get; set; }

    private readonly string _folder;
    private readonly Action<int>? _changeActiveCount;
    private readonly Action<DownloadTaskViewModel> _remove;
    private readonly ILogger _logger;
    private readonly Action<DownloadTaskViewModel> _onCompleted;
    private readonly Action _saveHistory;
    private readonly Func<IReadOnlyList<string>, DownloadPlaybackFile[]> _resolveMedia;
    private string[] _paths = [];
    private Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>>? _run;
    private CancellationTokenSource? _cancellation;

    internal DownloadTaskViewModel(string title, Uri? cover, string? author, string detail, string folder, Action<int>? changeActiveCount,
        Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>>? run,
        Action<DownloadTaskViewModel> remove, Action<DownloadTaskViewModel> onCompleted, Action saveHistory, Func<IReadOnlyList<string>, DownloadPlaybackFile[]> resolveMedia, ILogger logger)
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
        return string.Equals(_folder, other._folder, StringComparison.OrdinalIgnoreCase)
            && _paths.Any(path => other._paths.Any(candidate => ShareArtifactName(path, candidate)));
    }

    internal void AddOutputs(DownloadTaskViewModel other)
    {
        GroupKey ??= other.GroupKey;
        PgcType ??= other.PgcType;
        if (DisplayCover is null)
            Cover = other.DisplayCover ?? Cover;
        Author ??= other.Author;
        _paths = _paths.Union(other._paths, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var file in other.Files)
        {
            var current = Files.FirstOrDefault(item => string.Equals(item.Path, file.Path, StringComparison.OrdinalIgnoreCase));
            if (current is null)
            {
                Files.Add(file);
                MetadataRequested = false;
            }
            else if (current.Quality is null && file.Quality is not null)
            {
                Files[Files.IndexOf(current)] = file;
            }
        }

        UpdateOutputs();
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
            return DanmakuCopies()
                .GroupBy(DanmakuKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.MaxBy(File.GetLastWriteTimeUtc)!);
        }

        return _paths.Where(path => GetOutputKind(path) == kind);
    }

    private IEnumerable<string> DanmakuCopies()
        => _paths.Where(path => GetOutputKind(path) == DownloadOutputKind.Danmaku)
            .Concat(Files.Select(file => Path.ChangeExtension(file.Path, ".xml")).Where(File.Exists))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static string DanmakuKey(string path) => Path.Combine(Path.GetDirectoryName(path)!, ArtifactStem(path));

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
        var media = Files.ToLookup(file => ArtifactKey(file.Path), StringComparer.OrdinalIgnoreCase);
        return GetDownloadFiles().Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => GetOutputKind(path) is not null)
            .GroupBy(path =>
            {
                var file = media[ArtifactKey(path)].FirstOrDefault();
                return file is null ? ArtifactKey(path) : $"{file.VideoId}:{file.PartId}";
            }, StringComparer.OrdinalIgnoreCase)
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
                        || _paths.Any(subtitle => IsSubtitleFile(subtitle) && ShareArtifactName(path, subtitle))),
                    paths.Any(path => GetOutputKind(path) == DownloadOutputKind.Danmaku),
                    paths.Any(path => GetOutputKind(path) == DownloadOutputKind.Cover));
                return new DownloadedEpisode(group.Key, GetMediaTitle(primary), primary, GetFileCover(best ?? primary, includeVideoMetadata: true), paths,
                    labels, downloaded?.Quality, videos.Length > 0 && best is null, source,
                    downloaded is null ? null : GetDanmakuAction(downloaded));
            })
            .OrderBy(episode => episode.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string ArtifactKey(string path) => Path.Combine(Path.GetDirectoryName(path)!, ArtifactStem(path));

    internal string GetMediaTitle(string path)
    {
        if (!IsCollection)
            return Title;

        var file = Files.FirstOrDefault(file => ShareArtifactName(file.Path, path));
        return file?.OriginalTitle ?? EpisodeFilePrefix().Replace(ArtifactStem(path), string.Empty);
    }

    [GeneratedRegex(@"^\[P\d+\]\s*\d*\s+")]
    private static partial Regex EpisodeFilePrefix();

    internal IEnumerable<string> GetDownloadFiles() => _paths.Concat(DanmakuCopies());

    internal IEnumerable<string> GetEpisodeFiles(DownloadedEpisode episode)
        => episode.Paths.Concat(_paths.Where(path => IsSubtitleFile(path) && episode.Paths.Any(output => ShareArtifactName(path, output))));

    internal void ForgetDeletedFiles(HashSet<string> deleted, string[]? requestedFiles)
    {
        var paths = requestedFiles ?? _paths;
        if (requestedFiles is null && !paths.Any(deleted.Contains)
            && !Files.Any(file => deleted.Contains(Path.ChangeExtension(file.Path, ".xml"))))
        {
            return;
        }

        _paths = paths.Where(path => !deleted.Contains(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var file in Files.Where(file => deleted.Contains(file.Path)).ToArray())
        {
            Files.Remove(file);
        }

        UpdateOutputs();
    }

    internal void DeleteOutput(string path)
    {
        _paths = _paths.Union(DanmakuCopies(), StringComparer.OrdinalIgnoreCase).ToArray();
        var paths = GetOutputKind(path) == DownloadOutputKind.Danmaku
            ? DanmakuCopies().Where(item => ShareArtifactName(item, path)).ToArray()
            : new[] { path };
        foreach (var item in paths)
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
        _ => null,
    };

    private static bool ShareArtifactName(string first, string second)
    {
        if (!string.Equals(Path.GetDirectoryName(first), Path.GetDirectoryName(second), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var left = ArtifactStem(first);
        var right = ArtifactStem(second);
        return left.Equals(right, StringComparison.OrdinalIgnoreCase)
            || (IsSubtitleFile(first) && left.StartsWith(right + ".", StringComparison.OrdinalIgnoreCase))
            || (IsSubtitleFile(second) && right.StartsWith(left + ".", StringComparison.OrdinalIgnoreCase));
    }

    private static string ArtifactStem(string path)
        => FormatSuffix().Replace(Path.GetFileNameWithoutExtension(path), string.Empty);

    [GeneratedRegex(@" \[q(\d+) [^\]]+\]$")]
    private static partial Regex FormatSuffix();

    private static bool IsSubtitleFile(string path)
        => Path.GetExtension(path).ToLowerInvariant() is ".srt" or ".vtt"
            || (Path.GetExtension(path).Equals(".ass", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(path).Contains('.') && !File.Exists(Path.ChangeExtension(path, ".xml")));

    [ObservableProperty]
    public partial bool HasEmbeddedSubtitles { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayCover), nameof(VideoCover))]
    public partial Uri? Cover { get; set; }

    public Uri? DisplayCover => Cover is { IsAbsoluteUri: true } cover
        && Path.GetFileName(cover.AbsolutePath).StartsWith("transparent.png", StringComparison.OrdinalIgnoreCase)
        ? null
        : Cover;

    public Uri? VideoCover => GetOutputs(DownloadOutputKind.Cover).FirstOrDefault(File.Exists) is { } path
        ? new Uri(path)
        : DisplayCover;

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
        if (file is not null && this.Get<DownloadEngine>().FindCachedCover(file.VideoId, file.PartId) is { } cachedCover)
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

    public string? CardSecondaryText => IsComplete ? DanmakuStatus ?? Author : Status;

    public ObservableCollection<DownloadPlaybackFile> Files { get; } = [];

    private DownloadPlaybackFile? BestVideo => Files.Where(file => GetOutputKind(file.Path) == DownloadOutputKind.Video && File.Exists(file.Path)).OrderByDescending(file => QualityRank(file.Path)).FirstOrDefault();

    public bool CanPlay => Files.Count > 0;

    public bool HasVideoMenuActions => CanPlay && !IsCollection;

    private static int QualityRank(string path)
        => int.TryParse(FormatSuffix().Match(Path.GetFileNameWithoutExtension(path)).Groups[1].Value, out var quality)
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

    private string? FindDanmaku(DownloadPlaybackFile file)
        => DanmakuCopies().Where(path => ShareArtifactName(path, file.Path) && File.Exists(path))
            .MaxBy(File.GetLastWriteTimeUtc);


    private string? FindSubtitle(DownloadPlaybackFile file)
        => _paths.FirstOrDefault(path => IsSubtitleFile(path) && ShareArtifactName(path, file.Path) && File.Exists(path));

    private readonly Dictionary<string, (Uri? Cover, string? Fingerprint, bool HasSubtitles)> _mediaInfo = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _sharedEmbeddedCovers = [];
    private Task? _mediaInspection;

    internal Task InspectMediaAsync()
    {
        if (_mediaInspection is not null)
            return _mediaInspection;

        var paths = _paths.Where(path => GetOutputKind(path) is DownloadOutputKind.Video or DownloadOutputKind.Audio
            && !_mediaInfo.ContainsKey(path)).ToArray();
        return paths.Length == 0 ? Task.CompletedTask : _mediaInspection = InspectPendingMediaAsync(paths);
    }

    private async Task InspectPendingMediaAsync(string[] paths)
    {
        var result = await Task.Run(() => paths.Select(path => (Path: path, Artwork: Mp4EmbeddedCover.Read(path),
            HasSubtitles: Mp4SubtitleTracks.ContainsSubtitles(path))).ToArray());
        foreach (var media in result)
        {
            _mediaInfo[media.Path] = (media.Artwork.Cover, media.Artwork.Fingerprint, media.HasSubtitles);
        }

        _mediaInspection = null;
        UpdateOutputs();
        await InspectMediaAsync();
    }

    private void UpdateSharedEmbeddedCovers()
    {
        var media = Files.ToLookup(file => ArtifactKey(file.Path), StringComparer.OrdinalIgnoreCase);
        _sharedEmbeddedCovers = _paths
            .Where(path => _mediaInfo.GetValueOrDefault(path).Fingerprint is not null)
            .GroupBy(path => _mediaInfo[path].Fingerprint!)
            .Where(group => group.Select(path =>
            {
                var file = media[ArtifactKey(path)].FirstOrDefault();
                return file is null ? ArtifactKey(path) : $"{file.VideoId}:{file.PartId}";
            }).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.Key)
            .ToHashSet();
    }

    private void UpdateOutputs()
    {
        if (IsCollection)
            UpdateSharedEmbeddedCovers();

        HasVideoOutput = GetOutputs(DownloadOutputKind.Video).Any();
        HasAudioOutput = GetOutputs(DownloadOutputKind.Audio).Any();
        HasCoverOutput = GetOutputs(DownloadOutputKind.Cover).Any();
        OnPropertyChanged(nameof(VideoCover));
        HasDanmakuOutput = GetOutputs(DownloadOutputKind.Danmaku).Any();
        HasEmbeddedSubtitles = _paths.Any(path => IsSubtitleFile(path) || _mediaInfo.GetValueOrDefault(path).HasSubtitles);
        var best = BestVideo;
        DisplayQuality = best?.Quality;
        IsLocalFileMissing = CanPlay && !Files.Any(file => File.Exists(file.Path));
        TypeLabels = GetTypeLabels(HasVideoOutput, HasAudioOutput, HasEmbeddedSubtitles, HasDanmakuOutput, HasCoverOutput);
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(HasVideoMenuActions));
        OnPropertyChanged(nameof(DanmakuAction));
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

    public string DanmakuAction => GetDanmakuAction(BestVideo);

    private string GetDanmakuAction(DownloadPlaybackFile? file) => ResourceToolkit.GetLocalizedString(
        file is not null && FindDanmaku(file) is not null
            ? StringNames.DownloadRefreshDanmaku : StringNames.DownloadFetchDanmaku);

    [ObservableProperty]
    public partial bool IsPreparing { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    public partial double Progress { get; set; }

    public ObservableCollection<DownloadPartRow> Parts { get; } = [];

    internal DownloadPartControl? PartControl { get; set; }

    private bool _rerunParts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    public string ProgressText => $"{Progress:F0}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(CanCancel))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool IsPaused { get; set; }

    public bool CanCancel => IsRunning || IsPaused || (CanRetry && !IsCanceled);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool IsCanceled { get; private set; }

    public bool CanRemove => !IsRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool CanRetry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial bool IsComplete { get; set; }

    [RelayCommand]
    internal Task RunAsync() => RunCoreAsync(allParts: true);

    private async Task RunCoreAsync(bool allParts)
    {
        if (IsRunning || _run is not { } run)
        {
            return;
        }

        if (allParts)
            PartControl?.Reset();
        _rerunParts = false;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var resuming = IsPaused;
        IsPaused = false;
        IsCanceled = false;
        _pauseRequested = false;
        CanRetry = false;
        IsRunning = true;
        IsPreparing = true;
        if (!resuming)
        {
            Progress = 0;
        }
        Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
        var parts = new ConcurrentDictionary<int, DownloadPartProgress>();
        var rows = Parts.ToDictionary(row => row.Index);
        void PublishParts(bool updateStatus = true)
        {
            foreach (var part in parts.Values.OrderBy(part => part.Index))
            {
                var requestedStage = PartControl?.GetState(part.Index);
                if (requestedStage == DownloadPartStage.Removed)
                    continue;

                if (!rows.TryGetValue(part.Index, out var row))
                {
                    row = new DownloadPartRow(part.Index, part.Title, ChangePartState);
                    rows.Add(part.Index, row);
                    Parts.Add(row);
                }

                var displayedPart = requestedStage is { } stage && stage != part.Stage
                    && part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing or DownloadPartStage.Failed)
                    ? part with
                    {
                        Stage = stage,
                        BytesPerSecond = 0,
                        Progress = stage == DownloadPartStage.Canceled ? null : part.Progress,
                        DownloadedBytes = stage == DownloadPartStage.Canceled ? null : part.DownloadedBytes,
                        TotalBytes = stage == DownloadPartStage.Canceled ? null : part.TotalBytes,
                    }
                    : part;
                row.Update(displayedPart);
            }

            if (updateStatus && Parts.LastOrDefault(row => row.IsActive) is { } active)
            {
                Status = Parts.Count > 1 ? $"P{active.Index} · {active.Status}" : active.Status;
                TransferText = active.TransferText;
            }
            else if (updateStatus && parts.Values.Any(part => part.Stage == DownloadPartStage.Waiting))
            {
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
                TransferText = string.Empty;
            }
            else if (updateStatus)
                TransferText = string.Empty;
        }
        var progress = new DownloadProgress();
        var progressTimer = this.Get<DispatcherQueue>().CreateTimer();
        progressTimer.Interval = TimeSpan.FromMilliseconds(125);
        progressTimer.Tick += (_, _) =>
        {
            PublishParts();
            var value = progress.Value;
            if (!double.IsNaN(value))
            {
                IsPreparing = false;
                Progress = Math.Max(Progress, Math.Min(99, value * 100));
            }
        };
        progressTimer.Start();
        _changeActiveCount?.Invoke(1);

        try
        {
            var paths = await run(progress, part => parts[part.Index] = part, cancellation.Token);
            if (_rerunParts || PartControl?.HasPausedParts == true)
            {
                IsPaused = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.Paused);
                return;
            }
            if (paths.Count == 0)
            {
                if (!parts.IsEmpty && parts.Values.All(part => part.Stage is DownloadPartStage.Canceled or DownloadPartStage.Removed))
                {
                    FinishCancellation();
                    return;
                }
                CanRetry = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadNoOutput);
                this.Get<AppViewModel>().ShowTipCommand.Execute((Status, Richasy.WinUIKernel.Share.Base.InfoType.Warning));
                return;
            }

            if (parts.Values.Any(part => part.Stage == DownloadPartStage.Canceled))
            {
                CanRetry = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCanceled);
                return;
            }

            Complete(paths);
            _onCompleted(this);
            DeleteWorkspace();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (_pauseRequested)
            {
                IsPaused = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.Paused);
            }
            else
            {
                FinishCancellation();
            }
        }
        catch (Exception ex)
        {
            var detail = ErrorText.Describe(ex is AggregateException { InnerException: { } cause } ? cause : ex);
            _logger.LogError("Download failed: {Detail}", detail);
            CanRetry = true;
            Status = $"{ResourceToolkit.GetLocalizedString(StringNames.DownloadFailed)} · {detail}";
        }
        finally
        {
            _changeActiveCount?.Invoke(-1);
            progressTimer.Stop();
            foreach (var part in parts.Values.Where(part => part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing or DownloadPartStage.Failed or DownloadPartStage.Canceled or DownloadPartStage.Paused or DownloadPartStage.Removed)))
            {
                if (PartControl?.GetState(part.Index) is DownloadPartStage.Canceled or DownloadPartStage.Removed)
                    continue;

                if (IsPaused && cancellation.IsCancellationRequested)
                    PartControl?.SetState(part.Index, DownloadPartStage.Paused);

                parts[part.Index] = part with
                {
                    Stage = IsPaused ? DownloadPartStage.Paused
                        : cancellation.IsCancellationRequested ? DownloadPartStage.Canceled
                        : part.Stage == DownloadPartStage.Waiting ? DownloadPartStage.Skipped : DownloadPartStage.Failed,
                    Progress = IsPaused ? part.Progress : null,
                    BytesPerSecond = 0,
                    DownloadedBytes = IsPaused ? part.DownloadedBytes : null,
                    TotalBytes = IsPaused ? part.TotalBytes : null,
                };
            }

            PublishParts(updateStatus: false);
            _cancellation = null;
            IsRunning = false;
            IsPreparing = false;
            TransferText = string.Empty;
            if (_rerunParts && !cancellation.IsCancellationRequested)
                await RunCoreAsync(allParts: false);
            else if (IsCanceled && Parts.Count == 0 && parts.Values.Any(part => part.Stage == DownloadPartStage.Removed))
                _remove(this);
        }

    }

    private Task ChangePartState(int index, DownloadPartStage? stage)
    {
        PartControl?.SetState(index, stage);
        if (stage == DownloadPartStage.Removed)
        {
            if (Parts.FirstOrDefault(row => row.Index == index) is { } row)
                Parts.Remove(row);

            if (!IsRunning && Parts.Count == 0)
            {
                _remove(this);
                return Task.CompletedTask;
            }
        }

        if (stage == DownloadPartStage.Paused)
            return Task.CompletedTask;

        if (IsRunning)
        {
            _rerunParts = true;
            return Task.CompletedTask;
        }

        return RunCoreAsync(allParts: false);
    }

    private sealed class DownloadProgress : IProgress<double>
    {
        private double _value = double.NaN;

        public double Value => Volatile.Read(ref _value);

        public void Report(double value) => Volatile.Write(ref _value, value);
    }

    internal void Complete(IReadOnlyList<string> paths, bool grouped = false)
    {
        _paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var file in _resolveMedia(_paths))
        {
            var quality = file.Quality ?? (grouped || GetOutputKind(file.Path) != DownloadOutputKind.Video ? null : QualityLabel);
            if (quality is null && FormatSuffix().Match(Path.GetFileNameWithoutExtension(file.Path)) is { Success: true } format)
            {
                BBDownT.Core.Config.qualitys.TryGetValue(format.Groups[1].Value, out quality);
            }

            Files.Add(file with { Quality = quality });
        }

        GroupKey ??= Files.FirstOrDefault()?.GroupKey;
        UpdateOutputs();
        Progress = 100;
        _run = null;
        IsComplete = true;
        Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCompleted);
    }

    internal DownloadHistoryEntry GetHistoryEntry() => new(Title, Cover, Author, Detail, _folder, _paths, Files.ToArray(), GroupKey, PgcType);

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
                candidate.VersionLabel, FindDanmaku(candidate), FindSubtitle(candidate)))
            .ToArray();
        return new MediaSnapshot(file.Path, GetMediaTitle(file.Path))
        {
            LocalCover = GetFileCover(file.Path),
            LocalDanmakuPath = FindDanmaku(file),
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
                .OrderBy(file => Path.GetFileName(file.Path), StringComparer.OrdinalIgnoreCase)
                .Select(CreateLocalVideoSnapshot);
            var audio = GetOutputs(DownloadOutputKind.Audio).Where(File.Exists)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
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
                var activeText = ResourceToolkit.GetLocalizedString(FindDanmaku(file) is not null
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
                    var danmakuPath = FindDanmaku(file) ?? DanmakuKey(file.Path) + ".xml";
                    await DownloadedDanmaku.RefreshAsync(file.Path, file.PartId, (received, length) =>
                    {
                        IsDanmakuProgressIndeterminate = length is not > 0;
                        DanmakuProgress = length is > 0 ? Math.Min(100, 100d * received / length.Value) : 0;
                        DanmakuStatus = $"{activeText} · {received.Bytes().Humanize()}";
                    }, danmakuPath);
                    _paths = _paths.Union(new[] { danmakuPath }, StringComparer.OrdinalIgnoreCase).ToArray();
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
    private void Cancel()
    {
        _pauseRequested = false;
        if (_cancellation is { } cancellation)
        {
            cancellation.Cancel();
        }
        else if (CanCancel)
        {
            FinishCancellation();
        }
    }

    private bool _pauseRequested;

    [RelayCommand]
    private void Pause()
    {
        if (_cancellation is { IsCancellationRequested: false } cancellation)
        {
            _pauseRequested = true;
            cancellation.Cancel();
        }
    }

    private void FinishCancellation()
    {
        IsPaused = false;
        IsCanceled = DeleteWorkspace();
        CanRetry = true;
        Status = ResourceToolkit.GetLocalizedString(IsCanceled ? StringNames.DownloadCanceled : StringNames.DownloadCleanupFailed);
        if (IsCanceled)
        {
            foreach (var part in Parts)
            {
                part.Cancel();
                if (part.CanRetry)
                    PartControl?.SetState(part.Index, DownloadPartStage.Canceled);
            }
        }
    }

    internal bool DeleteWorkspace()
    {
        try
        {
            if (WorkingDirectory is { } directory)
            {
                Directory.Delete(directory, recursive: true);
            }

            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "清理下载临时文件失败");
            return false;
        }
    }

    [RelayCommand]
    private void Remove() => _remove(this);

    [RelayCommand]
    private async Task OpenFolderAsync() => _ = await Launcher.LaunchFolderPathAsync(_folder);
}

public sealed partial class DownloadPartRow(int index, string title, Func<int, DownloadPartStage?, Task> changeState) : ObservableObject
{
    private DownloadPartProgress? _part;

    public int Index { get; } = index;

    public string Title { get; } = $"P{index} · {title}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsSuccessful), nameof(IsInterrupted), nameof(IsFailed))]
    public partial DownloadPartStage Stage { get; private set; }

    public bool IsActive => Stage is DownloadPartStage.Resolving or DownloadPartStage.Extras or DownloadPartStage.Video
        or DownloadPartStage.Audio or DownloadPartStage.Muxing or DownloadPartStage.Retrying;

    public bool IsSuccessful => Stage is DownloadPartStage.Completed or DownloadPartStage.Existing;

    public bool IsInterrupted => Stage is DownloadPartStage.Paused or DownloadPartStage.Canceled;

    public bool IsFailed => Stage == DownloadPartStage.Failed;

    [ObservableProperty]
    public partial string StatusLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    [ObservableProperty]
    public partial bool CanPause { get; set; }

    [ObservableProperty]
    public partial bool CanContinue { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    public partial bool CanRetry { get; set; }

    [RelayCommand]
    private Task PauseAsync() => ChangeStateAsync(DownloadPartStage.Paused);

    [RelayCommand]
    private Task ContinueAsync() => ChangeStateAsync(null);

    [RelayCommand]
    private Task CancelAsync() => ChangeStateAsync(DownloadPartStage.Canceled);

    [RelayCommand]
    private Task RetryAsync() => ChangeStateAsync(null);

    [RelayCommand]
    private Task RemoveAsync() => ChangeStateAsync(DownloadPartStage.Removed);

    private async Task ChangeStateAsync(DownloadPartStage? stage)
    {
        CanPause = CanContinue = CanCancel = CanRetry = false;
        await changeState(Index, stage);
    }

    internal void Update(DownloadPartProgress part)
    {
        if (ReferenceEquals(_part, part))
        {
            return;
        }

        if (part.Stage == DownloadPartStage.Paused && part.DownloadedBytes is null
            && _part is { Stage: DownloadPartStage.Paused } previous)
            part = previous;

        _part = part;
        var status = part.Stage switch
        {
            DownloadPartStage.Resolving => StringNames.DownloadResolving,
            DownloadPartStage.Extras => StringNames.DownloadExtras,
            DownloadPartStage.Video => StringNames.DownloadVideoTrack,
            DownloadPartStage.Audio => StringNames.DownloadAudioTrack,
            DownloadPartStage.Muxing => StringNames.DownloadMuxing,
            DownloadPartStage.Retrying => StringNames.DownloadRetryingPart,
            DownloadPartStage.Completed or DownloadPartStage.Existing => StringNames.DownloadCompleted,
            DownloadPartStage.Failed => StringNames.DownloadFailed,
            DownloadPartStage.Canceled => StringNames.DownloadCanceled,
            DownloadPartStage.Paused => StringNames.Paused,
            DownloadPartStage.Skipped => StringNames.DownloadSkippedPart,
            _ => StringNames.DownloadWaiting,
        };
        var text = ResourceToolkit.GetLocalizedString(status);
        Stage = part.Stage;
        StatusLabel = text;
        Status = string.IsNullOrEmpty(part.Error) ? text : $"{text} · {part.Error}";
        IsIndeterminate = IsActive && !part.Progress.HasValue;
        Progress = part.Progress * 100 ?? 0;
        CanPause = IsActive || part.Stage == DownloadPartStage.Waiting;
        CanContinue = part.Stage == DownloadPartStage.Paused;
        CanCancel = CanPause || CanContinue;
        CanRetry = part.Stage == DownloadPartStage.Canceled;
        TransferText = part.DownloadedBytes is { } received
            ? $"{received.Bytes().Humanize()} / {(part.TotalBytes is { } total ? total.Bytes().Humanize() : "—")} · {((long)part.BytesPerSecond).Bytes().Humanize()}/s"
            : string.Empty;
    }

    internal void Cancel()
    {
        if (_part is { } part && part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing))
        {
            Update(part with { Stage = DownloadPartStage.Canceled, Progress = null });
        }
    }
}

public sealed record DownloadPlaybackFile(string Path, string Title, string VideoId, string PartId, string? EpisodeId = null, string? Quality = null, string? OriginalTitle = null)
{
    internal string GroupKey => EpisodeId is { } episodeId ? $"ep:{episodeId}" : $"av:{VideoId}";

    public string VersionLabel => Quality ?? Title;

    internal bool CheckAvailable()
    {
        if (File.Exists(Path))
        {
            return true;
        }

        this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing), Richasy.WinUIKernel.Share.Base.InfoType.Warning));
        return false;
    }

    internal Task PlayOnlineAsync()
    {
        var snapshot = EpisodeId is { } episodeId
            ? new MediaSnapshot(null, new EpisodeInformation(new MediaIdentifier(episodeId, null, null)))
            : new MediaSnapshot(new VideoInformation(new MediaIdentifier(VideoId, null, null), default))
            {
                PreferPart = new VideoPart(new MediaIdentifier(PartId, null, null), 0, 0),
            };
        return this.Get<AppViewModel>().OpenPlayerCommand.ExecuteAsync(snapshot);
    }
}


internal sealed record DownloadedEpisode(string Key, string Title, string Path, Uri? Cover, string[] Paths,
    IReadOnlyList<string> TypeLabels, string? Quality, bool IsMissing, DownloadPlaybackFile? Source, string? DanmakuAction)
{
    public string FileName => System.IO.Path.GetFileName(Path);

    internal bool HasSameCard(DownloadedEpisode other)
        => (Key, Title, Path, Cover, Quality, IsMissing) == (other.Key, other.Title, other.Path, other.Cover, other.Quality, other.IsMissing)
            && Source == other.Source && DanmakuAction == other.DanmakuAction
            && TypeLabels.SequenceEqual(other.TypeLabels);
}

internal sealed partial class DownloadedEpisodeCard : ObservableObject
{
    public DownloadedEpisodeCard(DownloadedEpisode episode) => Episode = episode;

    [ObservableProperty]
    public partial DownloadedEpisode Episode { get; set; }
}

internal enum DownloadOutputKind
{
    Video,
    Audio,
    Danmaku,
    Cover,
}

internal sealed record DownloadHistoryEntry(string Title, Uri? Cover, string? Author, string Detail, string Folder, string[] Paths, DownloadPlaybackFile[]? Media = null, string? GroupKey = null, EntertainmentType? PgcType = null);

[JsonSerializable(typeof(DownloadHistoryEntry[]))]
internal sealed partial class DownloadHistoryJsonContext : JsonSerializerContext;
