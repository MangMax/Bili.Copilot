// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 管理下载任务和已完成的下载记录.
/// </summary>
public sealed partial class DownloadPageViewModel : ObservableObject
{
    private readonly ILogger<DownloadPageViewModel> _logger;
    private DownloadHistoryStore? _history;
    private Task? _historyLoad;
    private bool _historyDirty;
    private bool _historyRecovered;

    public DownloadPageViewModel(ILogger<DownloadPageViewModel> logger)
        => _logger = logger;

    private readonly ObservableCollection<DownloadTaskViewModel> _completedTasks = [];
    public int ActiveDownloadCount => CurrentQueue.ActiveCount;

    public bool HasActiveDownloads => ActiveDownloadCount > 0;

    internal void ChangeActiveDownloadCount(long accountId, int delta)
    {
        var queue = GetQueue(accountId);
        queue.ActiveCount += delta;
        if (queue == CurrentQueue)
        {
            OnPropertyChanged(nameof(ActiveDownloadCount));
            OnPropertyChanged(nameof(HasActiveDownloads));
        }
    }

    /// <summary>
    /// 全部继续只恢复暂停的任务，重试由用户在对应的任务行发起.
    /// </summary>
    public bool HasResumableTasks => CurrentQueue.Tasks.Any(task => task.IsPaused);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VisibleTasks), nameof(IsEmpty), nameof(EmptyDescription), nameof(EmptyGlyph))]
    public partial bool ShowCompleted { get; set; } = true;

    public ObservableCollection<DownloadTaskViewModel> VisibleTasks => ShowCompleted ? _completedTasks : CurrentQueue.Tasks;

    [ObservableProperty]
    public partial bool IsSelecting { get; set; }

    partial void OnIsSelectingChanged(bool value)
    {
        foreach (var task in _completedTasks.Concat(CurrentQueue.Tasks))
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
        foreach (var task in CurrentQueue.Tasks.Where(task => task.IsRunning).ToArray())
        {
            if (task.PauseCommand.CanExecute(null))
                task.PauseCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void ResumeAll()
    {
        foreach (var task in CurrentQueue.Tasks.Where(task => task.IsPaused).ToArray())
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
            if (ShowCompleted)
                _completedTasks.Remove(task);
            else
                TryRemovePending(task);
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
        OnPropertyChanged(nameof(HasResumableTasks));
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
    public int PendingCount => CurrentQueue.Tasks.Count;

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

    private DownloadTaskViewModel AddTask(DownloadQueueItem item, DownloadRequest request, DownloadEngine engine,
        Func<IProgress<double>, Action<DownloadPartProgress>, CancellationToken, Task<IReadOnlyList<string>>> run)
    {
        async Task<IReadOnlyList<string>> RunAsync(IProgress<double> progress, Action<DownloadPartProgress> part, CancellationToken token)
        {
            await EnsureHistoryLoadedAsync().WaitAsync(token);
            return await run(progress, part, token);
        }

        var kind = ResourceToolkit.GetLocalizedString(request.Kind switch
        {
            DownloadKind.Audio => StringNames.Audio,
            DownloadKind.Cover => StringNames.DownloadCoverTag,
            DownloadKind.Danmaku => StringNames.Danmaku,
            DownloadKind.Subtitles => StringNames.Subtitle,
            _ => StringNames.Video,
        });
        var owner = new WeakReference<DownloadEngine>(engine);
        var accountId = item.AccountId;
        var episodes = item.Episodes;
        var task = new DownloadTaskViewModel(item.Title, item.Cover, item.Author, item.Quality is null ? kind : $"{kind} · {item.Quality}",
            request.OutputDirectory, delta => ChangeActiveDownloadCount(accountId, delta), RunAsync, Remove,
            completed => OnTaskCompleted(completed, owner.TryGetTarget(out var target) ? target : null),
            SaveHistory, paths => ReadMedia(paths, episodes), _logger, request.Kind);
        task.QueueItem = item;
        task.GroupKey = item.GroupKey;
        task.PgcType = item.PgcType;
        task.SourceUrl = request.Url;
        task.WorkingDirectory = request.WorkingDirectory;
        task.DownloadOwner = owner;
        // 数组在 NativeAOT 下无法封送到 ItemsSource，必须用 List。
        task.TypeLabels = new List<string> { kind };
        task.DisplayQuality = item.Quality;
        task.IsSelectionVisible = IsSelecting;
        task.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DownloadTaskViewModel.IsPaused))
                OnPropertyChanged(nameof(HasResumableTasks));
            if (args.PropertyName is nameof(DownloadTaskViewModel.IsRunning) && task.IsRunning)
            {
                _retryRemoval.Remove(task);
                SavePending(task);
            }
            else if (args.PropertyName is nameof(DownloadTaskViewModel.IsCanceled) && task.IsCanceled && !SavePending(task))
            {
                _retryRemoval.Add(task);
            }
        };
        GetQueue(accountId).Tasks.Insert(0, task);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
        return task;
    }

    internal DownloadTaskViewModel? FindActiveDownload(string videoUrl, string? batchUrl = null)
        => CurrentQueue.Tasks.FirstOrDefault(task => (task.IsRunning || task.IsPaused)
            && (task.SourceUrl == videoUrl || (batchUrl is not null && task.SourceUrl == batchUrl)));

    private void Remove(DownloadTaskViewModel task)
    {
        if (_completedTasks.Remove(task))
        {
            SaveHistory();
        }
        else if (task.CanManageTask)
        {
            TryRemovePending(task);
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
        if (task.QueueItem is { } item)
            GetQueue(item.AccountId).Tasks.Remove(task);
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
        _awaitingHistorySave.Add(task);
        SaveHistory();
        // 旧账户的任务可以继续完成，缺失的元数据留待下次打开下载页时补全。
        if (existing.VideoCover is null && engine is not null && ReferenceEquals(engine, GlobalDependencies.Accounts.Current?.Get<DownloadEngine>()))
            _ = LoadDownloadMetadataAsync();
    }

    internal Task EnsureHistoryLoadedAsync() => _historyLoad ??= LoadHistoryAsync();

    private async Task LoadHistoryAsync()
    {
        try
        {
            var directory = Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "Downloads");
            var history = new DownloadHistoryStore(Path.Combine(directory, "history.json"), _logger);
            var videoLabel = ResourceToolkit.GetLocalizedString(StringNames.DownloadVideo);
            var restored = await Task.Run(() => Restore(history.Read(videoLabel)));
            _history = history;
            _historyRecovered = history.State == DownloadHistoryState.Recovered;

            // 首次读取失败后还可能有本次会话完成的下载。重试只合并这些新任务，不覆盖它们。
            var current = _completedTasks.ToArray();
            foreach (var task in restored)
            {
                if (current.FirstOrDefault(task.BelongsToSameVideo) is { } existing)
                    existing.AddOutputs(task);
                else
                    _completedTasks.Add(task);
            }

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(CompletedCount));
            OnPropertyChanged(nameof(CanEnterBatch));
            OnPropertyChanged(nameof(ShowCleanMissing));
            if (history.State == DownloadHistoryState.Missing && restored.Count > 0)
                SaveHistory();
        }
        catch (Exception ex)
        {
            _history = null;
            _logger.LogError(ex, "读取下载记录失败");
        }
    }

    private List<DownloadTaskViewModel> Restore(IReadOnlyList<DownloadHistoryEntry> entries)
    {
        var restored = new List<DownloadTaskViewModel>();
        var identified = new Dictionary<string, DownloadTaskViewModel>(StringComparer.Ordinal);
        // 优先恢复有标识的记录，旧版单独保存的附件仍按目录与文件名归并。
        foreach (var entry in entries.OrderByDescending(entry => entry.GroupKey is not null || entry.Media is { Length: > 0 })
            .ThenByDescending(entry => entry.Paths.Any(path => Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))))
        {
            var task = new DownloadTaskViewModel(entry.Title, entry.Cover, entry.Author, entry.Detail, entry.Folder,
                null, null, Remove, completed => OnTaskCompleted(completed, null), SaveHistory, _ => entry.Media ?? [], _logger);
            task.GroupKey = entry.GroupKey;
            task.PgcType = entry.PgcType;
            task.Complete(entry.Paths, entry.GroupKey is not null, deferInspection: true, ownedDanmaku: entry.OwnedDanmakuPaths ?? []);
            var existing = task.GroupKey is { } key
                ? identified.GetValueOrDefault(key)
                : restored.FirstOrDefault(task.BelongsToSameVideo);
            if (existing is not null)
                existing.AddOutputs(task, deferInspection: true);
            else
            {
                restored.Add(task);
                if (task.GroupKey is { } groupKey)
                    identified.Add(groupKey, task);
            }
        }

        return restored;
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
        var selected = tasks.Where(task => _completedTasks.Contains(task) && task.CanRemove && !task.IsUpdatingDanmaku).ToHashSet();
        return DeleteDownloadFiles(selected.SelectMany(task => task.GetDownloadFiles()), selected);
    }

    internal int DeleteEpisodeFiles(DownloadTaskViewModel task, DownloadedEpisode episode)
        => DeleteDownloadFiles(task.GetEpisodeFiles(episode), [task], episode);

    internal void RemoveEpisodeRecord(DownloadTaskViewModel task, DownloadedEpisode episode)
    {
        task.ForgetDeletedFiles(task.GetEpisodeFiles(episode).ToHashSet(StringComparer.OrdinalIgnoreCase), true, episode);
        if (!task.HasOutputs)
            _completedTasks.Remove(task);

        SaveHistory();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(CanEnterBatch));
        OnPropertyChanged(nameof(ShowCleanMissing));
    }

    private int DeleteDownloadFiles(IEnumerable<string> files, HashSet<DownloadTaskViewModel> selected, DownloadedEpisode? episode = null)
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
            task.ForgetDeletedFiles(deleted, selected.Contains(task), episode);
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
        if (_historyLoad is { IsCompleted: true } && _history is null or { State: DownloadHistoryState.Unavailable })
            _historyLoad = null;

        await EnsureHistoryLoadedAsync();
        if (_history is null or { State: DownloadHistoryState.Unavailable })
            ShowHistoryWarning(StringNames.DownloadHistoryUnavailable);
        else if (_historyDirty)
            SaveHistory();

        if (_historyRecovered)
        {
            _historyRecovered = false;
            ShowHistoryWarning(StringNames.DownloadHistoryRecovered);
        }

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

    private DownloadPlaybackFile[] ReadMedia(IReadOnlyList<string> paths, IReadOnlyDictionary<string, string>? episodes)
    {
        if (_history?.ReadMediaIndex() is not { } index)
            return [];

        return paths.Where(index.ContainsKey)
            .Select(path =>
            {
                var file = index[path];
                return file with { EpisodeId = episodes?.GetValueOrDefault(file.PartId) };
            }).ToArray();
    }

    private void SaveHistory()
    {
        _historyDirty = _history?.Save(_completedTasks.Select(task => task.GetHistoryEntry()).ToArray()) != true;
        if (_historyDirty)
            ShowHistoryWarning(StringNames.DownloadHistoryUnavailable);
        else
            _awaitingHistorySave.RemoveAll(task => SavePending(task, remove: true));
    }

    private void ShowHistoryWarning(StringNames message)
        => this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(message), Richasy.WinUIKernel.Share.Base.InfoType.Warning));
}
