// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;
using System.Collections.ObjectModel;
using System.Globalization;

namespace BiliCopilot.UI.ViewModels.Core;

internal sealed record DownloadQueueChanged(DownloadTaskViewModel? RemovedTask = null);

public sealed partial class DownloadPageViewModel
{
    private sealed class AccountQueue
    {
        public ObservableCollection<DownloadTaskViewModel> Tasks { get; } = [];

        public int ActiveCount { get; set; }

        public Task? Load { get; set; }

        public bool RetryLoad { get; set; }
    }

    private readonly Dictionary<long, AccountQueue> _queues = [];
    private readonly HashSet<DownloadTaskViewModel> _retryRemoval = [];
    private readonly List<DownloadTaskViewModel> _awaitingHistorySave = [];
    private DownloadQueueStore? _queueStore;

    private DownloadQueueStore QueueStore => _queueStore ??= new(Path.Combine(
        Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "Downloads", "Queue"));

    private AccountQueue CurrentQueue => GetQueue(GlobalDependencies.Accounts.CurrentUid ?? 0);

    private IEnumerable<DownloadTaskViewModel> PendingAcrossAccounts => _queues.Values.SelectMany(queue => queue.Tasks);

    internal int UnfinishedCount => PendingAcrossAccounts.Count(task => !task.IsCanceled || _retryRemoval.Contains(task)) + _awaitingHistorySave.Count;

    private AccountQueue GetQueue(long uid)
    {
        if (!_queues.TryGetValue(uid, out var queue))
        {
            queue = new();
            _queues.Add(uid, queue);
        }

        return queue;
    }

    internal void OnAccountChanged()
    {
        WeakReferenceMessenger.Default.Send(new DownloadQueueChanged());
        IsSelecting = false;
        foreach (var task in PendingAcrossAccounts)
        {
            task.IsSelected = false;
            task.IsSelectionVisible = false;
        }

        OnPropertyChanged(nameof(VisibleTasks));
        OnPropertyChanged(nameof(PendingCount));
        OnPropertyChanged(nameof(ActiveDownloadCount));
        OnPropertyChanged(nameof(HasActiveDownloads));
        OnPropertyChanged(nameof(HasResumableTasks));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanEnterBatch));
    }

    private bool TryRemovePending(DownloadTaskViewModel task)
    {
        if (task.IsRunning || task.QueueItem is not { } item || !GetQueue(item.AccountId).Tasks.Contains(task))
            return false;

        try
        {
            if (!QueueStore.RemoveTask(item, task.DeleteWorkspace))
            {
                ShowHistoryWarning(StringNames.DownloadCleanupFailed);
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _retryRemoval.Add(task);
            _logger.LogWarning(ex, "移除下载队列记录失败");
            ShowHistoryWarning(StringNames.DownloadQueueSaveFailed);
            return false;
        }

        _retryRemoval.Remove(task);
        task.Invalidate();
        DetachQueueItem(task);
        GetQueue(item.AccountId).Tasks.Remove(task);
        return true;
    }

    internal async Task<bool> PauseAndSaveAsync()
    {
        var running = PendingAcrossAccounts.Where(task => task.IsRunning).ToArray();
        try
        {
            await Task.WhenAll(running.Select(task => task.PauseForExitAsync()));
        }
        catch (TimeoutException ex)
        {
            _logger.LogWarning(ex, "等待下载任务暂停超时");
            return false;
        }

        if (_awaitingHistorySave.Count > 0)
            SaveHistory();

        var saved = _awaitingHistorySave.Count == 0;
        foreach (var task in _retryRemoval.ToArray())
        {
            saved &= TryRemovePending(task);
        }

        foreach (var task in PendingAcrossAccounts.Where(task => !task.IsCanceled && !_retryRemoval.Contains(task)))
        {
            saved &= !task.IsRunning && SavePending(task);
        }

        return saved;
    }

    internal Task RestoreQueueAsync()
    {
        if (GlobalDependencies.Accounts.CurrentUid is not { } uid)
        {
            return Task.CompletedTask;
        }

        var queue = GetQueue(uid);
        if (queue.Load is null || (queue.RetryLoad && queue.Load.IsCompleted))
        {
            queue.RetryLoad = false;
            queue.Load = RestoreAsync(uid, queue);
        }

        return queue.Load;
    }

    private async Task RestoreAsync(long uid, AccountQueue queue)
    {
        try
        {
            var store = QueueStore;
            var failures = new List<Exception>();
            var known = queue.Tasks.Select(task => task.QueueItem?.Id).ToHashSet();
            var saved = await Task.Run(() => store.Read(uid, failures.Add));
            if (GlobalDependencies.Accounts.Current is not { } session || GlobalDependencies.Accounts.CurrentUid != uid)
            {
                queue.RetryLoad = true;
                return;
            }

            known.UnionWith(queue.Tasks.Concat(_awaitingHistorySave).Select(task => task.QueueItem?.Id));
            foreach (var item in saved)
            {
                if (!known.Add(item.Id))
                {
                    continue;
                }

                var task = Enqueue(item, session.Get<DownloadEngine>());
                task.Status = ResourceToolkit.GetLocalizedString(StringNames.Paused);
                task.IsPaused = true;
            }

            if (failures.Count > 0)
            {
                queue.RetryLoad = failures.Any(error => error is IOException or UnauthorizedAccessException);
                _logger.LogWarning(failures[0], "跳过 {Count} 条无法读取的下载任务", failures.Count);
                ShowHistoryWarning(StringNames.DownloadQueueReadFailed);
            }
        }
        catch (Exception ex)
        {
            queue.RetryLoad = true;
            _logger.LogWarning(ex, "读取下载队列失败");
            ShowHistoryWarning(StringNames.DownloadQueueReadFailed);
        }
    }

    private static async Task<Dictionary<int, string>?> GetPartCidsAsync(IPlayerService player, string url, CancellationToken token)
    {
        var id = new Uri(url).Segments.Last().TrimEnd('/');
        if (id.StartsWith("ss", StringComparison.Ordinal))
        {
            var season = await player.GetPgcPageDetailAsync(id[2..], cancellationToken: token);
            if (season.Information.Identifier.Id != id[2..])
                return null;

            // BBDownT 的正片序号不计预告。
            return season.Episodes?.Where(episode => !episode.GetExtensionIfNotNull<bool>(EpisodeExtensionDataId.IsPreview))
                .Select((episode, i) => (Index: i + 1, Cid: episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid)))
                .ToDictionary(episode => episode.Index, episode => episode.Cid.ToString(CultureInfo.InvariantCulture));
        }

        if (!id.StartsWith("av", StringComparison.Ordinal))
            return null;

        var video = await player.GetVideoPageDetailAsync(new MediaIdentifier(id[2..], null, null), token);
        return video.Information.Identifier.Id == id[2..] && !video.IsInteractiveVideo
            ? video.Parts?.ToDictionary(part => part.Index, part => part.Identifier.Id) : null;
    }

    internal DownloadTaskViewModel Enqueue(DownloadQueueItem item, DownloadEngine engine)
    {
        var request = item.CreateRequest(this.Get<AppViewModel>().FFmpegPath, InternalHttpExtensions.VideoUserAgent);
        var control = new DownloadPartControl(request.WorkingDirectory!);
        var needsLookup = item.NeedsPartLookup;
        DownloadTaskViewModel task = null!;
        void ApplyParts(DownloadQueueItem queued)
        {
            foreach (var index in queued.CanceledParts)
                control.SetState(index, DownloadPartStage.Canceled);

            foreach (var index in queued.RemovedParts)
                control.SetState(index, DownloadPartStage.Removed);

            task.PartDurations.Clear();
            foreach (var (index, duration) in queued.Durations)
                task.PartDurations[index] = duration;
        }

        task = AddTask(item, request, engine, async (progress, partProgress, token) =>
            {
                var session = GlobalDependencies.Accounts.Current;
                Dictionary<int, string>? cids = null;
                if (needsLookup && session is not null && task.IsCurrentAccount)
                {
                    try
                    {
                        cids = await GetPartCidsAsync(session.Get<IPlayerService>(), item.Url, token);
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        _logger.LogDebug(ex, "无法核对下载分集，交由引擎检查现有文件");
                    }
                }

                token.ThrowIfCancellationRequested();
                var credentials = GlobalDependencies.Accounts.Current?.Credentials;
                if ((needsLookup && !ReferenceEquals(session, GlobalDependencies.Accounts.Current))
                    || credentials?.GetToken() is not { } current || current.UserId != item.AccountId)
                {
                    throw new InvalidOperationException(ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueWrongAccount));
                }

                if (needsLookup && task.QueueItem is { } queued)
                {
                    foreach (var index in queued.CanceledParts.Concat(queued.RemovedParts))
                        control.SetState(index, null);

                    task.QueueItem = queued.MatchParts(cids);
                    ApplyParts(task.QueueItem);
                    needsLookup = false;
                }

                task.RestoreCompletedParts();
                var authenticated = request with
                {
                    PartProgress = partProgress,
                    PartControl = control,
                    Cookie = credentials.GetCookieString(),
                    AccessToken = current.AccessToken ?? string.Empty,
                    QueuePositionChanged = task.ReportQueuePosition,
                };
                return await Task.Run(() => engine.DownloadAsync(authenticated, progress, token), token);
            });
        task.PartControl = control;
        ApplyParts(item);

        task.ReadPartIndex = () => _history?.ReadMediaIndex(includeSidecars: true);
        task.SaveQueue = () => SavePending(task);
        return task;
    }

    private static void DetachQueueItem(DownloadTaskViewModel task)
    {
        task.QueueItem = null;
        task.ReadPartIndex = null;
        task.SaveQueue = null;
    }

    private bool SavePending(DownloadTaskViewModel task, bool remove = false)
    {
        if (task.QueueItem is not { } item)
        {
            return true;
        }

        try
        {
            if (remove || task.IsCanceled)
            {
                QueueStore.Remove(item);
                if (remove)
                {
                    DetachQueueItem(task);
                }
            }
            else
            {
                QueueStore.Save(item);
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "保存下载队列失败");
            ShowHistoryWarning(StringNames.DownloadQueueSaveFailed);
            return false;
        }
    }
}
