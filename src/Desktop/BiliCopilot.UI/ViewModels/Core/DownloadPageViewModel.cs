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

    /// <summary>
    /// 全部继续只恢复暂停的任务，重试由用户在对应的任务行发起.
    /// </summary>
    public bool HasResumableTasks => _pendingTasks.Any(task => task.IsPaused);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleTasks), nameof(IsEmpty), nameof(EmptyDescription), nameof(EmptyGlyph))]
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

    partial void OnShowCompletedChanged(bool value)
    {
        IsSelecting = false;
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
    }

    [RelayCommand]
    private void ToggleSelection() => IsSelecting = !IsSelecting;

    [RelayCommand]
    private void PauseAll()
    {
        foreach (var task in _pendingTasks.Where(task => task.IsRunning).ToArray())
        {
            if (task.PauseCommand.CanExecute(null))
                task.PauseCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void ResumeAll()
    {
        foreach (var task in _pendingTasks.Where(task => task.IsPaused).ToArray())
        {
            if (task.RunCommand.CanExecute(null))
                task.RunCommand.Execute(null);
        }
    }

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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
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

    /// <summary>
    /// 已下载记录数，用于标签页计数徽标.
    /// </summary>
    public int CompletedCount => _completedTasks.Count;

    /// <summary>
    /// 下载中队列任务数，用于标签页计数徽标.
    /// </summary>
    public int PendingCount => _pendingTasks.Count;

    /// <summary>
    /// 当前标签页有可操作的任务时才允许进入批量管理模式.
    /// </summary>
    public bool CanEnterBatch => VisibleTasks.Count > 0;

    /// <summary>
    /// 清理失效记录入口仅在已下载标签页且有记录时出现.
    /// </summary>
    public bool ShowCleanMissing => ShowCompleted && VisibleTasks.Count > 0;

    public string EmptyDescription => ResourceToolkit.GetLocalizedString(ShowCompleted ? StringNames.DownloadCompletedEmpty : StringNames.DownloadTaskEmpty);

    /// <summary>
    /// 空态插画图标：下载中队列引导用户去发起下载，已下载列表则强调收藏入库.
    /// </summary>
    public string EmptyGlyph => (string)Microsoft.UI.Xaml.Application.Current.Resources[
        ShowCompleted ? "IconCollections" : "IconArrowDownload"];

    internal DownloadTaskViewModel AddTask(string title, Uri? cover, string? author, DownloadRequest request, string? groupKey, string? quality, IReadOnlyDictionary<string, string>? episodes, EntertainmentType? pgcType, DownloadEngine engine,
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
        var owner = new WeakReference<DownloadEngine>(engine);
        var task = new DownloadTaskViewModel(title, cover, author, quality is null ? kind : $"{kind} · {quality}",
            request.OutputDirectory, ChangeActiveDownloadCount, run, Remove, completed => OnTaskCompleted(completed, owner.TryGetTarget(out var target) ? target : null),
            SaveHistory, paths => ReadMedia(paths, episodes), _logger, request.Kind);
        task.GroupKey = groupKey;
        task.PgcType = pgcType;
        task.SourceUrl = request.Url;
        task.WorkingDirectory = request.WorkingDirectory;
        task.DownloadOwner = owner;
        // 数组在 NativeAOT 下无法封送到 ItemsSource，必须用 List。
        task.TypeLabels = new List<string> { kind };
        task.DisplayQuality = quality;
        task.IsSelectionVisible = IsSelecting;
        task.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DownloadTaskViewModel.IsPaused))
                OnPropertyChanged(nameof(HasResumableTasks));
        };
        _pendingTasks.Insert(0, task);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
        OnPropertyChanged(nameof(HasResumableTasks));
    }

    private void OnTaskCompleted(DownloadTaskViewModel task, DownloadEngine? engine)
    {
        _pendingTasks.Remove(task);
        OnPropertyChanged(nameof(HasResumableTasks));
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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
        _ = existing.InspectMediaAsync();
        SaveHistory();
        // 旧账户的任务可以继续完成，缺失的元数据留待下次打开下载页时补全。
        if (existing.VideoCover is null && engine is not null && ReferenceEquals(engine, GlobalDependencies.Accounts.Current?.Get<DownloadEngine>()))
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
            null, null, Remove, completed => OnTaskCompleted(completed, null), SaveHistory, paths => (entry.Media ?? []).Concat(ReadMedia(paths, null, mediaIndex))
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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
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
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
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
        // 下载页和历史记录跨账户共享，按本次加载取得服务，避免把共享对象绑定到某个会话。
        if (_completedTasks.Count == 0 || GlobalDependencies.Accounts.Current is not { } session)
            return;

        var player = session.Get<IPlayerService>();
        var downloader = session.Get<DownloadEngine>();
        var changed = false;
        foreach (var task in _completedTasks.ToArray())
        {
            if (!ReferenceEquals(session, GlobalDependencies.Accounts.Current))
                break;

            var key = task.GroupKey;
            var missingTitles = task.Files.Any(file => file.OriginalTitle is null);
            var missingEpisodeCovers = key?.StartsWith("ss:", StringComparison.Ordinal) == true
                && task.Files.Any(file => downloader.FindCachedCover(file.VideoId, file.PartId) is null);
            if (key is null
                || (!missingTitles && task.VideoCover is not null && ((task.PgcType is not null && key.StartsWith("ss:", StringComparison.Ordinal) && !missingEpisodeCovers)
                    || key.StartsWith("ugc:", StringComparison.Ordinal)))
                || task.MetadataRequestedBy?.BelongsTo(session) == true)
            {
                continue;
            }

            var request = new DownloadMetadataRequest(session);
            task.MetadataRequestedBy = request;
            try
            {
                if (key.StartsWith("ep:", StringComparison.Ordinal)
                    || ((task.VideoCover is null || task.PgcType is null || missingEpisodeCovers || missingTitles) && key.StartsWith("ss:", StringComparison.Ordinal)))
                {
                    var byEpisode = key.StartsWith("ep:", StringComparison.Ordinal);
                    var pgc = await player.GetPgcPageDetailAsync(byEpisode ? null : key[3..], byEpisode ? key[3..] : null);
                    if (!request.CanApply(GlobalDependencies.Accounts.Current, task.MetadataRequestedBy))
                        continue;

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
                        if (!request.CanApply(GlobalDependencies.Accounts.Current, task.MetadataRequestedBy))
                            break;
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
                        task.MetadataRequestedBy = null;
                        continue;
                    }

                    var video = await player.GetVideoPageDetailAsync(new MediaIdentifier(videoId, null, null));
                    if (!request.CanApply(GlobalDependencies.Accounts.Current, task.MetadataRequestedBy))
                        continue;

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
                if (ReferenceEquals(task.MetadataRequestedBy, request))
                    task.MetadataRequestedBy = null;
                _logger.LogDebug(ex, "加载下载记录信息失败");
            }
            finally
            {
                if (!ReferenceEquals(session, GlobalDependencies.Accounts.Current) && ReferenceEquals(task.MetadataRequestedBy, request))
                    task.MetadataRequestedBy = null;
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

        var artifacts = new DownloadArtifactIndex(_paths.Concat(other._paths).Where(IsMedia), Files.Concat(other.Files));
        return _paths.Any(path => other._paths.Any(candidate =>
            artifacts.Matches(path, IsSubtitleFile(path), candidate, IsSubtitleFile(candidate))));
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
                MetadataRequestedBy = null;
            }
            else
            {
                var merged = current.MergeMetadata(file);
                if (merged != current)
                    Files[Files.IndexOf(current)] = merged;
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
            return _artifacts.DanmakuGroups(DanmakuCopies())
                .Select(group => group.MaxBy(File.GetLastWriteTimeUtc)!)
                .OrderBy(DownloadFileName.Order).ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
        }

        // 文件管理的用户意图是「找第几集」，必须按分P序号排列；
        // 字母序会把补档/分批下载的历史打乱成 P01,P02,P10… 之外的随机观感.
        return _paths.Where(path => GetOutputKind(path) == kind)
            .OrderBy(DownloadFileName.Order).ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<string> DanmakuCopies()
        => _paths.Where(path => GetOutputKind(path) == DownloadOutputKind.Danmaku)
            .Concat(Files.Select(file => Path.ChangeExtension(file.Path, ".xml")).Where(File.Exists))
            .Distinct(StringComparer.OrdinalIgnoreCase);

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
        return GetDownloadFiles().Distinct(StringComparer.OrdinalIgnoreCase)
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

    internal IEnumerable<string> GetDownloadFiles() => _paths.Concat(DanmakuCopies());

    internal IEnumerable<string> GetEpisodeFiles(DownloadedEpisode episode)
        => episode.Paths.Where(path => string.Equals(EpisodeKey(path), episode.Key, StringComparison.OrdinalIgnoreCase));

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
            ? _artifacts.DanmakuDeletionPaths(DanmakuCopies(), path)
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
        ".srt" or ".vtt" => DownloadOutputKind.Subtitle,
        ".ass" when IsSubtitleFile(path) => DownloadOutputKind.Subtitle,
        _ => null,
    };

    private static bool IsMedia(string path) => GetOutputKind(path) is DownloadOutputKind.Video or DownloadOutputKind.Audio;

    private bool ShareArtifactName(string first, string second)
        => _artifacts.Matches(first, IsSubtitleFile(first), second, IsSubtitleFile(second));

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

    private string? FindDanmaku(DownloadPlaybackFile file)
        => DanmakuCopies().Where(path => ShareArtifactName(path, file.Path) && File.Exists(path))
            .MaxBy(File.GetLastWriteTimeUtc);


    private string? FindSubtitle(DownloadPlaybackFile file)
        => _artifacts.FindSubtitle(file.Path, _paths.Where(path => IsSubtitleFile(path) && File.Exists(path)));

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
        _sharedEmbeddedCovers = _paths
            .Where(path => _mediaInfo.GetValueOrDefault(path).Fingerprint is not null)
            .GroupBy(path => _mediaInfo[path].Fingerprint!)
            .Where(group => group.Select(EpisodeKey).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            .Select(group => group.Key)
            .ToHashSet();
    }

    private void UpdateOutputs()
    {
        _artifacts = new DownloadArtifactIndex(_paths.Where(IsMedia), Files);
        if (IsCollection)
            UpdateSharedEmbeddedCovers();

        StorageText = ComputeStorageText();
        HasVideoOutput = GetOutputs(DownloadOutputKind.Video).Any();
        HasAudioOutput = GetOutputs(DownloadOutputKind.Audio).Any();
        HasCoverOutput = GetOutputs(DownloadOutputKind.Cover).Any();
        OnPropertyChanged(nameof(VideoCover));
        HasDanmakuOutput = GetOutputs(DownloadOutputKind.Danmaku).Any();
        HasEmbeddedSubtitles = _paths.Any(path => IsSubtitleFile(path) || _mediaInfo.GetValueOrDefault(path).HasSubtitles);
        var best = BestVideo;
        // 合集内各集清晰度不一致时，展示其中一集的清晰度有误导性，改由「合集」标签承担身份说明.
        var mixedQualities = Files.Where(file => file.Quality is not null)
            .Select(file => file.Quality).Distinct().Skip(1).Any();
        DisplayQuality = IsCollection && mixedQualities ? null : best?.Quality;
        IsLocalFileMissing = CanPlay && !Files.Any(file => File.Exists(file.Path));
        TypeLabels = GetTypeLabels(HasVideoOutput, HasAudioOutput, HasEmbeddedSubtitles, HasDanmakuOutput, HasCoverOutput);
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(HasVideoMenuActions));
        OnPropertyChanged(nameof(DanmakuAction));
    }

    private string? ComputeStorageText()
    {
        var files = _paths.Where(File.Exists).ToArray();
        if (files.Length == 0)
        {
            return null;
        }

        long totalBytes = 0;
        foreach (var path in files)
        {
            totalBytes += new FileInfo(path).Length;
        }

        var sizeText = totalBytes.FormatByteSize();
        // 字幕、封面等附件可能与视频不同名，不参与分集身份判定。
        var videos = files.Where(path => GetOutputKind(path) == DownloadOutputKind.Video).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (DownloadPlaybackFile.SingleNumber(Files, videos) is { } number)
            return $"P{number} · {sizeText}";

        var episodeCount = GetEpisodes().Count(episode => videos.Count == 0 || episode.Paths.Any(videos.Contains));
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

    public string DanmakuAction => GetDanmakuAction(BestVideo);

    private string GetDanmakuAction(DownloadPlaybackFile? file) => ResourceToolkit.GetLocalizedString(
        file is not null && FindDanmaku(file) is not null
            ? StringNames.DownloadRefreshDanmaku : StringNames.DownloadFetchDanmaku);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarIndeterminate), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsPreparing { get; set; }

    /// <summary>
    /// 任务级进度条不定动画的最终开关：排队/解析元数据期（IsPreparing）
    /// 或活动分P处于无字节进度语义的阶段（IsTransferIndeterminate）均为真.
    /// </summary>
    public bool IsBarIndeterminate => IsPreparing || IsTransferIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSecondaryText))]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial double Progress { get; set; }

    /// <summary>
    /// 任务级进度条是否走不定动画：活动分P处于解析/混流等无字节进度语义的阶段时，
    /// 用确定的残留百分比会画出「假进度」，与分P行的不定动画保持同一规则.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarIndeterminate), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsTransferIndeterminate { get; set; }

    public ObservableCollection<DownloadPartRow> Parts { get; } = [];

    internal Dictionary<int, double> PartDurations { get; } = new();

    internal DownloadPartControl? PartControl { get; set; }

    internal WeakReference<DownloadEngine>? DownloadOwner { get; set; }

    private bool _multiPartBatch;

    private (DownloadPlaybackFile? Video, string? Issue) ResolvePartVideo(int index)
    {
        if (_downloadKind != DownloadKind.Video || DownloadOwner?.TryGetTarget(out var owner) != true
            || owner is null || !ReferenceEquals(owner, GlobalDependencies.Accounts.Current?.Get<DownloadEngine>()))
            return default;

        try
        {
            if (PartControl?.GetCompletedVideo(index) is not { } video)
                return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));

            var relative = Path.GetRelativePath(_folder, video.Path);
            if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));

            var match = _resolveMedia(new[] { video.Path }).FirstOrDefault(file => file.PartId == video.Cid
                && !string.IsNullOrWhiteSpace(file.VideoId) && string.Equals(file.Path, video.Path, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartIndexUnavailable))
                : (match, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "读取分集下载文件失败");
            return (null, ResourceToolkit.GetLocalizedString(StringNames.DownloadPartVideoUnavailable));
        }
    }

    private bool _rerunParts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer), nameof(CompactTransferText))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompactTransferText))]
    public partial string SpeedText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CompactTransferText))]
    public partial string RemainingText { get; private set; } = string.Empty;

    public string CompactTransferText => (SpeedText.Length > 0 ? $"{SpeedText} · {TransferText}" : TransferText)
        + (RemainingText.Length > 0 ? $" · {RemainingText}" : string.Empty);

    public string ProgressText => $"{Progress:F0}%";

    private bool HasPercent => ShowsProgress && !IsBarIndeterminate && Progress > 0
        && (!IsPaused || !Parts.Any(row => row.HasTransfer && !row.HasKnownProgress));

    public bool ShowsBigPercent => TotalPartCount <= 1 && HasPercent;

    public string BatchPercentText => TotalPartCount > 1 && HasPercent ? $"{ProgressLabel} {ProgressText}" : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove), nameof(CanCancel), nameof(ShowsProgress), nameof(ProgressOpacity), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel), nameof(ShowsProgress), nameof(ProgressOpacity), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool IsPaused { get; set; }

    /// <summary>
    /// 是否展示进度条与百分比：下载进行中、暂停或失败时；失败行保留进度快照，
    /// 用户才能判断「重试是否值得」（几乎下完与刚开始失败是完全不同的决策）.
    /// </summary>
    public bool ShowsProgress => IsRunning || IsPaused || HasFailed;

    /// <summary>
    /// 进度区透明度：暂停时进度条冻结，用降透明度让「已停下」在扫视列表时一眼可辨，
    /// 而不是只靠两个小字.
    /// </summary>
    public double ProgressOpacity => IsPaused && !IsRunning ? 0.65 : 1.0;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartSummaryText), nameof(HasPartSummary))]
    public partial int CompletedPartCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartSummaryText), nameof(HasPartSummary), nameof(ShowsBigPercent), nameof(ProgressLabel), nameof(BatchPercentText))]
    public partial int TotalPartCount { get; private set; }

    /// <summary>
    /// 多分P任务的整体进度摘要，例如「已完成 4/8 集」；无法统计时为空.
    /// </summary>
    public string PartSummaryText => TotalPartCount > 1
        ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadPartsCompletedSummary), CompletedPartCount, TotalPartCount)
        : string.Empty;

    public string ProgressLabel => ResourceToolkit.GetLocalizedString(
        TotalPartCount > 1 ? StringNames.DownloadBatchProgressLabel : StringNames.DownloadFileProgress);

    public bool HasPartSummary => PartSummaryText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProgress), nameof(ShowsBigPercent), nameof(BatchPercentText))]
    public partial bool HasFailed { get; private set; }

    /// <summary>
    /// 任务级失败的错误详情与建议；仅在失败后呈现，重试开始时清空.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailureDetail))]
    public partial string FailureDetail { get; private set; } = string.Empty;

    public bool HasFailureDetail => FailureDetail.Length > 0;

    [RelayCommand]
    internal Task RunAsync() => RunCoreAsync(allParts: true);

    private async Task RunCoreAsync(bool allParts)
    {
        if (IsRunning || _run is not { } run)
        {
            return;
        }

        if (allParts)
            PartControl?.Reset(resumeOnly: IsPaused);
        _rerunParts = false;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var resuming = IsPaused;
        IsPaused = false;
        IsCanceled = false;
        _pauseRequested = false;
        CanRetry = false;
        HasFailed = false;
        FailureDetail = string.Empty;
        IsRunning = true;
        IsPreparing = true;
        Volatile.Write(ref _queuePosition, 0);
        if (!resuming)
        {
            Progress = 0;
        }
        Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
        var parts = new ConcurrentDictionary<int, DownloadPartProgress>();
        var rows = Parts.ToDictionary(row => row.Index);
        void PublishParts(bool updateStatus = true)
        {
            // 同一轮按 Index 只保留最后一次回报。计数与行更新使用同一份快照。
            var pageCount = 0;
            var removedCount = 0;
            foreach (var part in parts.Values.OrderBy(part => part.Index))
            {
                pageCount = Math.Max(pageCount, part.PageCount);
                var requestedStage = PartControl?.GetState(part.Index);
                if (requestedStage == DownloadPartStage.Removed || part.Stage == DownloadPartStage.Removed)
                {
                    removedCount++;
                    continue;
                }

                if (!rows.TryGetValue(part.Index, out var row))
                {
                    row = new DownloadPartRow(part.Index, part.Title, ChangePartState)
                    {
                        ResolveVideo = ResolvePartVideo,
                        DurationLabel = DownloadTransferText.FormatDuration(PartDurations.GetValueOrDefault(part.Index)),
                    };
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

            _multiPartBatch |= pageCount > 1 || parts.Count > 1;
            TotalPartCount = DownloadBatchProgress.TotalParts(Parts.Count, pageCount, removedCount);
            CompletedPartCount = Parts.Count(row => row.IsSuccessful);
            var active = Parts.LastOrDefault(row => row.IsActive);
            RemainingText = updateStatus ? active?.RemainingText ?? string.Empty : string.Empty;
            SpeedText = updateStatus ? active?.SpeedText ?? string.Empty : string.Empty;
            if (updateStatus && active is not null)
            {
                TransferText = active.ScopeTransferText(TotalPartCount);
                Status = TotalPartCount > 1 && !active.HasTransfer
                    ? $"P{active.Index} · {active.StatusLabel}" : active.StatusLabel;
            }
            else if (updateStatus && Parts.Any(row => row.Stage == DownloadPartStage.Waiting))
            {
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadWaiting);
                TransferText = TotalPartCount == 1 && Parts.FirstOrDefault() is { Stage: DownloadPartStage.Waiting } waiting
                    ? waiting.ScopeTransferText(TotalPartCount) : string.Empty;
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
            var queuePosition = Volatile.Read(ref _queuePosition);
            if (queuePosition > 0 && Parts.Count == 0 && IsPreparing)
            {
                Status = string.Format(
                    ResourceToolkit.GetLocalizedString(StringNames.DownloadQueuedPosition), queuePosition);
            }
            else if (queuePosition == -1 && Parts.Count == 0 && IsPreparing)
            {
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadResolving);
            }

            var value = progress.Value;
            if (!double.IsNaN(value))
            {
                IsPreparing = false;
                var active = Parts.LastOrDefault(row => row.IsActive);
                if (TotalPartCount > 1)
                {
                    Progress = Math.Min(99, GetBatchProgress());
                    IsTransferIndeterminate = active?.IsIndeterminate == true;
                }
                else
                {
                    // 单分P任务：行首百分比与进度条必须采用和字节行相同的字节加权口径，
                    // 否则「89%」「37%」「进度条位置」三个数字同屏互斥，用户无法采信任何一个.
                    if (active is null && Parts.FirstOrDefault() is { Stage: DownloadPartStage.Waiting, ShowsProgress: true } waiting)
                    {
                        Progress = Math.Min(99, waiting.Progress);
                        IsTransferIndeterminate = false;
                    }
                    else if (active is { IsTransferring: true, IsIndeterminate: false })
                    {
                        Progress = Math.Min(99, active.Progress);
                        IsTransferIndeterminate = false;
                    }
                    else
                    {
                        Progress = Math.Min(99, value * 100);
                        IsTransferIndeterminate = IsRunning && active is not null;
                    }
                }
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
                // 字幕任务无产出时，准确说明两种可能（无字幕或仅有AI字幕被过滤），其余类型保持通用提示.
                Status = ResourceToolkit.GetLocalizedString(_downloadKind == DownloadKind.Subtitles
                    ? StringNames.DownloadSubtitleEmpty
                    : StringNames.DownloadNoOutput);
                this.Get<AppViewModel>().ShowTipCommand.Execute((Status, Richasy.WinUIKernel.Share.Base.InfoType.Warning));
                return;
            }

            if (parts.Values.Any(part => part.Stage == DownloadPartStage.Canceled))
            {
                CanRetry = true;
                Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadCanceled);
                return;
            }

            PublishParts(updateStatus: false);
            FinishDownload(paths);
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
            var flattened = ex is AggregateException { InnerException: { } cause } ? cause : ex;
            var detail = ErrorText.Describe(flattened);
            StringNames? advice = ErrorText.Classify(flattened) switch
            {
                ErrorText.FailureKind.NeedLogin => StringNames.DownloadFailNeedLogin,
                ErrorText.FailureKind.NeedVip => StringNames.DownloadFailNeedVip,
                ErrorText.FailureKind.RegionLocked => StringNames.DownloadFailRegionLocked,
                ErrorText.FailureKind.RateLimited => StringNames.DownloadFailRateLimited,
                ErrorText.FailureKind.NotFound => StringNames.DownloadFailNotFound,
                ErrorText.FailureKind.Network => StringNames.DownloadFailNetwork,
                ErrorText.FailureKind.Disk => StringNames.DownloadFailDisk,
                ErrorText.FailureKind.StaleResource => StringNames.DownloadFailStale,
                _ => null,
            };
            if (advice is { } adviceKey)
            {
                var adviceText = ResourceToolkit.GetLocalizedString(adviceKey);
                if (!detail.Contains(adviceText, StringComparison.Ordinal))
                    detail = $"{detail}。{adviceText}";
            }

            _logger.LogError("Download failed: {Detail}", detail);
            CanRetry = true;
            HasFailed = true;
            // 状态行保持简短可扫读，错误主因与建议独立成行红色呈现，
            // 避免多段文本挤在一行、用户无法判断该重试还是去检查磁盘.
            Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadFailed);
            FailureDetail = detail;
            this.Get<AppViewModel>().ShowTipCommand.Execute((
                string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadFailedTip), Title),
                Richasy.WinUIKernel.Share.Base.InfoType.Error));
        }
        finally
        {
            _changeActiveCount?.Invoke(-1);
            progressTimer.Stop();
            foreach (var part in parts.Values.Where(part => part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing or DownloadPartStage.Failed or DownloadPartStage.Canceled or DownloadPartStage.Paused or DownloadPartStage.Removed)))
            {
                if (PartControl?.GetState(part.Index) is DownloadPartStage.Canceled or DownloadPartStage.Removed)
                    continue;

                if (IsPaused)
                {
                    var snapshot = part.OnTaskPaused();
                    parts[part.Index] = snapshot;
                    if (snapshot.Stage == DownloadPartStage.Paused && cancellation.IsCancellationRequested)
                        PartControl?.SetState(part.Index, DownloadPartStage.Paused);
                    continue;
                }

                parts[part.Index] = part with
                {
                    Stage = cancellation.IsCancellationRequested ? DownloadPartStage.Canceled
                        : part.Stage == DownloadPartStage.Waiting ? DownloadPartStage.Skipped : DownloadPartStage.Failed,
                    Progress = null,
                    BytesPerSecond = 0,
                    DownloadedBytes = null,
                    TotalBytes = null,
                };
            }

            PublishParts(updateStatus: false);
            _cancellation = null;
            IsRunning = false;
            IsPreparing = false;
            IsTransferIndeterminate = false;
            if (IsPaused)
                RefreshStoppedBatch();
            else
                TransferText = string.Empty;

            if (_rerunParts && !cancellation.IsCancellationRequested)
                await RunCoreAsync(allParts: false);
            else if (IsCanceled && Parts.Count == 0 && parts.Values.Any(part => part.Stage == DownloadPartStage.Removed))
                _remove(this);
        }

    }

    private double GetBatchProgress() => DownloadBatchProgress.Calculate(
        CompletedPartCount, TotalPartCount, Parts.Where(row => !row.IsSuccessful).Select(row => row.ByteFraction));

    private void FinishDownload(IReadOnlyList<string> paths)
    {
        Complete(paths);
        this.Get<AppViewModel>().ShowTipCommand.Execute((
            string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadCompletedTip), Title),
            Richasy.WinUIKernel.Share.Base.InfoType.Success));
        _onCompleted(this);
        DeleteWorkspace();
    }

    private void RefreshStoppedBatch()
    {
        if (IsComplete)
            return;

        var state = DownloadBatchProgress.AfterStop(
            TotalPartCount, Parts.Count, CompletedPartCount,
            Parts.Any(row => row.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting),
            Parts.Any(row => row.Stage is DownloadPartStage.Failed or DownloadPartStage.Skipped));
        if (state == DownloadBatchProgress.StopState.Canceled)
        {
            if (!IsCanceled)
                FinishCancellation();
            return;
        }

        if (state != DownloadBatchProgress.StopState.Paused)
        {
            IsPaused = false;
            IsCanceled = false;
            TransferText = SpeedText = string.Empty;
            if (state == DownloadBatchProgress.StopState.Completed)
            {
                FailureDetail = string.Empty;
                if (PartControl?.GetStoppedOutputs(Parts.Select(row => row.Index)) is { Length: > 0 } paths)
                {
                    HasFailed = CanRetry = false;
                    FinishDownload(paths);
                    return;
                }

                // 整批路径校验失败时，只撤销无法独立确认产出的分P，清除旧的满额字节快照。
                FailureDetail = ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing);
                foreach (var row in Parts)
                {
                    if (PartControl?.GetStoppedOutputs(new[] { row.Index }) is not { Length: > 0 })
                        row.Update(new(row.Index, row.Title, DownloadPartStage.Failed, Error: FailureDetail));
                }

                CompletedPartCount = Parts.Count(row => row.IsSuccessful);
                // 例如 200/201 集按整数显示时也不能舍入为 100%。
                Progress = Math.Min(99, GetBatchProgress());
            }
            else
            {
                Progress = GetBatchProgress();
            }

            HasFailed = CanRetry = true;
            Status = ResourceToolkit.GetLocalizedString(StringNames.DownloadFailed);
            return;
        }

        var paused = Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Paused && row.HasTransfer);
        paused ??= Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Waiting && row.HasTransfer);
        paused ??= Parts.FirstOrDefault(row => row.Stage == DownloadPartStage.Paused);
        TransferText = paused?.ScopeTransferText(TotalPartCount) ?? string.Empty;
        var label = ResourceToolkit.GetLocalizedString(StringNames.Paused);
        Status = TotalPartCount > 1 && paused is { HasTransfer: false } ? $"P{paused.Index} · {label}" : label;
        Progress = TotalPartCount > 1 ? GetBatchProgress() : paused?.Progress ?? 0;
        OnPropertyChanged(nameof(BatchPercentText));
    }

    private Task ChangePartState(int index, DownloadPartStage? stage)
    {
        if (IsComplete)
            return Task.CompletedTask;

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

        // 取消或移除单集不能隐式启动已暂停的批次。
        if (!IsRunning && stage is DownloadPartStage.Canceled or DownloadPartStage.Removed)
        {
            if (stage == DownloadPartStage.Canceled)
                Parts.FirstOrDefault(row => row.Index == index)?.Cancel();
            else
                TotalPartCount = Math.Max(Parts.Count, TotalPartCount - 1);

            RefreshStoppedBatch();
            return Task.CompletedTask;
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

    /// <summary>
    /// 由下载引擎回调：排队位次（1 起），<c>null</c> 表示已拿到下载槽位.
    /// 在后台线程调用，这里只写 volatile 字段，由进度定时器在 UI 线程读取.
    /// </summary>
    internal void ReportQueuePosition(int? position)
        => Volatile.Write(ref _queuePosition, position ?? -1);

    private int _queuePosition;

    internal void Complete(IReadOnlyList<string> paths, bool grouped = false)
    {
        _paths = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // 删除等待项会缩小批次。仅按完成缓存与媒体索引共同确认的路径和 CID 保存原分集号。
        var numbers = new Dictionary<string, (string Cid, int Index)>(StringComparer.OrdinalIgnoreCase);
        if (_multiPartBatch && PartControl is { } control)
        {
            foreach (var row in Parts.Where(row => row.IsSuccessful))
            {
                if (control.GetCompletedVideo(row.Index) is { } video)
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
                    var danmakuPath = FindDanmaku(file) ?? Path.ChangeExtension(file.Path, ".xml");
                    await DownloadedDanmaku.RefreshAsync(file.Path, file.PartId, (received, length) =>
                    {
                        IsDanmakuProgressIndeterminate = length is not > 0;
                        DanmakuProgress = length is > 0 ? Math.Min(100, 100d * received / length.Value) : 0;
                        DanmakuStatus = $"{activeText} · {received.FormatByteSize()}";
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
        HasFailed = false;
        FailureDetail = string.Empty;
        TransferText = SpeedText = string.Empty;
        Progress = 0;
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
    private Task OpenFolderAsync() => OpenOutputFolderAsync(_paths, episode: false);

    internal async Task OpenOutputFolderAsync(IEnumerable<string> paths, bool episode = true)
    {
        var output = paths.Where(path => GetOutputKind(path) is not null).OrderBy(GetOutputKind).FirstOrDefault(File.Exists);
        var folder = DownloadFileName.Folder(output, episode);
        _ = await Launcher.LaunchFolderPathAsync(folder ?? _folder);
    }
}

public sealed partial class DownloadPartRow(int index, string title, Func<int, DownloadPartStage?, Task> changeState) : ObservableObject
{
    private DownloadPartProgress? _part;
    private DownloadPlaybackFile? _video;

    internal Func<int, (DownloadPlaybackFile? Video, string? Issue)>? ResolveVideo { get; init; }

    [ObservableProperty]
    public partial bool CanPlayLocal { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlaybackIssue))]
    public partial string? PlaybackIssue { get; private set; }

    public bool HasPlaybackIssue => PlaybackIssue is not null;

    internal void RefreshLocalVideo()
    {
        (_video, PlaybackIssue) = IsSuccessful && ResolveVideo is { } resolve ? resolve(Index) : default;
        CanPlayLocal = _video is not null;
    }

    [RelayCommand]
    private async Task PlayLocalAsync()
    {
        var expected = _video;
        RefreshLocalVideo();
        if (_video is not { } file || file != expected)
        {
            this.Get<AppViewModel>().ShowTipCommand.Execute((PlaybackIssue ?? ResourceToolkit.GetLocalizedString(StringNames.DownloadPartIndexUnavailable), Richasy.WinUIKernel.Share.Base.InfoType.Warning));
            return;
        }

        await this.Get<AppViewModel>().OpenPlayerCommand.ExecuteAsync(new MediaSnapshot(file.Path, Title));
    }

    internal string DurationLabel { get; init; } = string.Empty;

    [ObservableProperty]
    public partial string CompletedInfo { get; private set; } = string.Empty;

    public int Index { get; } = index;

    public string Title { get; } = title.StartsWith($"P{index} ", StringComparison.OrdinalIgnoreCase)
        ? title : $"P{index} · {title}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive), nameof(IsSuccessful), nameof(IsInterrupted), nameof(IsFailed), nameof(ShowsProgress))]
    public partial DownloadPartStage Stage { get; private set; }

    /// <summary>
    /// 等待和暂停时只展示有确定进度的轨道.
    /// </summary>
    public bool ShowsProgress => IsActive || (Stage is DownloadPartStage.Waiting or DownloadPartStage.Paused && Progress > 0);

    public bool IsActive => Stage is DownloadPartStage.Resolving or DownloadPartStage.Extras or DownloadPartStage.Video
        or DownloadPartStage.Audio or DownloadPartStage.Muxing or DownloadPartStage.Retrying;

    /// <summary>
    /// 是否正在传输字节（视频/音频轨道）：只有这个阶段的分P进度才是字节口径，
    /// 才能用于驱动任务级进度条；解析/混流等阶段没有可信的字节进度.
    /// </summary>
    public bool IsTransferring => Stage is DownloadPartStage.Video or DownloadPartStage.Audio;

    /// <summary>
    /// 当前分P已传字节占其总量的比例（0-1），优先用精确字节数推算。
    /// 与量化到整数的 <see cref="Progress"/> 不同，这个值在暂停后重新解析、
    /// 引擎清空百分比时仍然有效，任务级批次进度用它才能不在恢复瞬间回退.
    /// </summary>
    internal double ByteFraction { get; private set; }

    internal bool HasKnownProgress => _part is { Progress: not null } or { DownloadedBytes: not null, TotalBytes: > 0 };

    public bool IsSuccessful => Stage is DownloadPartStage.Completed or DownloadPartStage.Existing;

    public bool IsInterrupted => Stage is DownloadPartStage.Paused or DownloadPartStage.Canceled;

    public bool IsFailed => Stage == DownloadPartStage.Failed;

    [ObservableProperty]
    public partial string StatusLabel { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Status { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProgress))]
    public partial double Progress { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTransfer))]
    public partial string TransferText { get; set; } = string.Empty;

    public bool HasTransfer => TransferText.Length > 0;

    internal string RemainingText { get; private set; } = string.Empty;

    private string ProgressPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 任务级聚合视图使用的传输文本：不含百分比，避免与行首大号百分比重复.
    /// </summary>
    private string AggregateTransferText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SpeedText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanPause { get; set; }

    [ObservableProperty]
    public partial bool CanContinue { get; set; }

    [ObservableProperty]
    public partial bool CanCancel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemovePart))]
    public partial bool CanRetry { get; set; }

    /// <summary>
    /// 是否可从列表移除该分P：与可重试的终态范围一致.
    /// </summary>
    public bool CanRemovePart => CanRetry;

    /// <summary>
    /// 失败分P的错误摘要，供行内直接展示；无错误时为空.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorDetail { get; set; } = string.Empty;

    public bool HasError => ErrorDetail.Length > 0;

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

        if (part.Stage == DownloadPartStage.Waiting)
        {
            var checkpoint = _part is { Stage: DownloadPartStage.Paused or DownloadPartStage.Waiting } ? _part : null;
            var waiting = DownloadTransferText.WaitingProgress(
                part.DownloadedBytes, part.TotalBytes, checkpoint?.DownloadedBytes, checkpoint?.TotalBytes);
            part = part with { DownloadedBytes = waiting.Received, TotalBytes = waiting.Total, Progress = waiting.Fraction };
        }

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
        RefreshLocalVideo();
        CompletedInfo = IsSuccessful
            ? part.DownloadedBytes is > 0 ? part.DownloadedBytes.Value.FormatByteSize() : DurationLabel
            : string.Empty;
        StatusLabel = text;
        Status = string.IsNullOrEmpty(part.Error) ? text : $"{text} · {part.Error}";
        // 进度条只在传输轨道（视频/音频）携带可信字节进度时才走确定模式；
        // 解析、混流等阶段没有进度语义，一律转不定动画，避免用上一轮的
        // 残留字节画出一条「假 45%」的实心进度条.
        var isTransferStage = part.Stage is DownloadPartStage.Video or DownloadPartStage.Audio;
        ByteFraction = part is { DownloadedBytes: { } receivedBytes, TotalBytes: { } totalBytes } && totalBytes > 0
            ? Math.Clamp((double)receivedBytes / totalBytes, 0, 1)
            : Math.Clamp(part.Progress ?? 0, 0, 1);
        IsIndeterminate = IsActive && (!isTransferStage || !HasKnownProgress);
        Progress = isTransferStage || part.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting ? ByteFraction * 100 : 0;
        // 暂停按钮只对真正在传输/解析的活动分P有意义；等待中的分P还没开始，
        // 对它只能取消（踢出队列），挂一个暂停图标会让用户以为有东西正在流动.
        CanPause = IsActive;
        CanContinue = part.Stage == DownloadPartStage.Paused;
        CanCancel = IsActive || part.Stage is DownloadPartStage.Paused or DownloadPartStage.Waiting;
        CanRetry = part.Stage is DownloadPartStage.Canceled or DownloadPartStage.Failed or DownloadPartStage.Skipped;
        ErrorDetail = part.Stage is DownloadPartStage.Failed or DownloadPartStage.Skipped
            ? DownloadErrorDetail.Format(part.Error, ResourceToolkit.GetLocalizedString(StringNames.DownloadFailDisk))
            : string.Empty;
        SpeedText = isTransferStage && part.BytesPerSecond > 0 ? $"{((long)part.BytesPerSecond).FormatByteSize()}/s" : string.Empty;
        if ((!isTransferStage && !CanContinue && part.Stage != DownloadPartStage.Waiting) || part.DownloadedBytes is not { } received)
        {
            RemainingText = ProgressPrefix = TransferText = AggregateTransferText = string.Empty;
            return;
        }

        var bytes = received.FormatByteSize();
        var total = part.TotalBytes?.FormatByteSize();
        var fraction = part.TotalBytes is > 0 ? ByteFraction : part.Progress;
        RemainingText = isTransferStage ? FormatTimeRemaining(part) : string.Empty;
        var remaining = RemainingText.Length > 0 ? $" · {RemainingText}" : string.Empty;
        ProgressPrefix = DownloadTransferText.FormatProgressPrefix(bytes, total, fraction);
        TransferText = ProgressPrefix + remaining;
        AggregateTransferText = DownloadTransferText.FormatProgressPrefix(bytes, total, fraction, includePercent: false);
    }

    internal string ScopeTransferText(int pageCount)
    {
        if (pageCount <= 1 || !HasTransfer)
            return AggregateTransferText;

        return $"P{Index} · {ProgressPrefix}";
    }

    internal static string FormatTimeRemaining(DownloadPartProgress part)
    {
        if (part is not { BytesPerSecond: > 0, TotalBytes: { } total, DownloadedBytes: { } received }
            || total <= received)
        {
            return string.Empty;
        }

        var seconds = Math.Max(1.0, Math.Ceiling((total - received) / part.BytesPerSecond));
        var remaining = TimeSpan.FromSeconds(seconds).Humanize(precision: 1);
        return string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadTimeRemaining), remaining);
    }

    internal void Cancel()
    {
        if (_part is { } part && part.Stage is not (DownloadPartStage.Completed or DownloadPartStage.Existing))
        {
            Update(part with { Stage = DownloadPartStage.Canceled, Progress = null, DownloadedBytes = null, TotalBytes = null, BytesPerSecond = 0 });
        }
    }
}

public sealed partial record DownloadPlaybackFile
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
    public string FileName => System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>
    /// 卡片副标题使用的文件元数据：体积与写入时间。标题已经承载了分P名，
    /// 再放一遍文件名等于两行互相重复、没有任何增量信息.
    /// </summary>
    public string MetadataText
    {
        get
        {
            if (!File.Exists(Path))
            {
                return ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing);
            }

            var info = new FileInfo(Path);
            return $"{info.Length.FormatByteSize()} · {info.LastWriteTime:d}";
        }
    }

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
    Subtitle,
}

internal sealed record DownloadHistoryEntry(string Title, Uri? Cover, string? Author, string Detail, string Folder, string[] Paths, DownloadPlaybackFile[]? Media = null, string? GroupKey = null, EntertainmentType? PgcType = null);

[JsonSerializable(typeof(DownloadHistoryEntry[]))]
internal sealed partial class DownloadHistoryJsonContext : JsonSerializerContext;

internal static class ByteSizeFormatting
{
    /// <summary>
    /// 格式化字节数。Humanizer 在数值为 0 时输出小写「0 b」，在字节语义下应为「0 B」，这里统一修正.
    /// </summary>
    internal static string FormatByteSize(this long bytes) => bytes == 0 ? "0 B" : bytes.Bytes().Humanize();
}
