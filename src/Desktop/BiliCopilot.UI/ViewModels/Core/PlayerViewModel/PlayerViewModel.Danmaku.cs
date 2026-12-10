// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;
using System.ComponentModel;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    private DanmakuLoadSession? _danmakuLoadSession;
    private bool _isDanmakuClosed;
    private int _danmakuPlaybackVersion;
    private bool _isDanmakuViewModelObserved;

    private void ObserveDanmakuVisibility()
    {
        if (_isDanmakuViewModelObserved)
        {
            return;
        }

        _isDanmakuViewModelObserved = true;
        Danmaku.PropertyChanged += OnDanmakuRenderPropertyChanged;
    }

    private void OnDanmakuRenderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DanmakuRenderViewModel.IsShowDanmaku))
        {
            return;
        }

        if (!Danmaku.IsShowDanmaku)
        {
            // Hiding danmaku stops pending segment downloads; the network cost of a
            // hidden pool is never paid. Re-showing reloads only when nothing is cached.
            _danmakuLoadSession?.Cancel();
            IsDanmakuLoading = false;
            return;
        }

        if (_isDanmakuClosed || Window?.IsClosed != false || Player?.IsPlaybackInitialized != true
            || !LiveCapabilities.SupportsDanmakuTimeline || Danmaku.GetCachedDanmakus().Count > 0)
        {
            return;
        }

        InitializeDanmakuCommand.Execute(default);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InitializeDanmakuAsync()
    {
        _danmakuLoadSession?.Cancel();
        if (_isDanmakuClosed || Window is null || Window.IsClosed)
        {
            return;
        }

        ObserveDanmakuVisibility();
        if (!SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsShowDanmaku, true))
        {
            // 弹幕开关关闭时不发起任何弹幕网络下载（首次进入时视图模型尚未回读设置，
            // 因此这里直接读设置存储）；控制条必须保持可用——否则用户没有任何 UI 路径
            // 能重新打开弹幕（#280），重新打开时由属性监听触发补载.
            IsDanmakuControlVisible = true;
            IsDanmakuLoading = false;
            return;
        }

        SettingsToolkit.DeleteLocalSetting(Models.Constants.SettingNames.IsDanmakuEnabled);
        IsDanmakuEnabled = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsDanmakuEnabled, true);
        IsDanmakuControlVisible = IsDanmakuEnabled;
        if (!IsDanmakuEnabled)
        {
            IsDanmakuLoading = false;
            return;
        }

        if (!LiveCapabilities.SupportsDanmakuTimeline)
        {
            // 直播弹幕走实时准入（#196）：连接、准入与注入由 LiveConnectorViewModel 持有；
            // 这里把视频弹幕的样式设置重新读入并显示面板，不加载时间轴分片，也不进入重放。
            Danmaku.ReloadOptions();
            Danmaku.ResetStyle();
            IsDanmakuControlVisible = true;
            IsDanmakuLoading = false;
            return;
        }

        try
        {
            if (_snapshot.Type == Models.Constants.BiliMediaType.Downloaded)
            {
                var version = _danmakuPlaybackVersion;
                var path = _snapshot.LocalPath!;
                var danmakuPath = _snapshot.LocalDanmakuPath;
                var items = await Task.Run(() => DownloadedDanmaku.Load(path, danmakuPath));
                if (version != _danmakuPlaybackVersion || _isDanmakuClosed || Window.IsClosed)
                {
                    return;
                }

                IsDanmakuControlVisible = items.Count > 0;
                Danmaku.Title = Title;
                Danmaku.Initialize(items);
                Danmaku.DanmakuCountText = items.Count > 0
                    ? string.Format(ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DanmakuCountTemplate), items.Count.ToString("N0"))
                    : ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DanmakuEmpty);
                return;
            }

            string aid;
            string cid;
            double duration;
            if (_snapshot.Type == Models.Constants.BiliMediaType.Video)
            {
                var connector = (VideoConnectorViewModel)Connector;
                aid = connector._view.Information.Identifier.Id;
                cid = connector._part.Identifier.Id;
                duration = connector._part.Duration;
                Danmaku.Title = connector._view.Information.Identifier.Title;
            }
            else if (_snapshot.Type == Models.Constants.BiliMediaType.Pgc)
            {
                var connector = (PgcConnectorViewModel)Connector;
                aid = connector._episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Aid).ToString();
                cid = connector._episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid).ToString();
                duration = connector._episode.Duration ?? 0;
                Danmaku.Title = $"{connector.SeasonTitle} - {connector.EpisodeTitle}";
            }
            else
            {
                return;
            }

            // Snapshot identifiers before the first await; never read a new connector from old work.
            var segmentCount = Convert.ToInt32(Math.Ceiling(TimeSpan.FromSeconds(duration).TotalMinutes / 6.0));
            _danmakuLoadSession ??= new DanmakuLoadSession(
                this.Get<IDanmakuService>(),
                action => queue.TryEnqueue(() => action()),
                state =>
                {
                    if (_isDanmakuClosed || Window is null || Window.IsClosed)
                    {
                        return;
                    }

                    if (state.Error is not null)
                    {
                        logger.LogError(state.Error, "获取弹幕分片失败");
                        return;
                    }

                    IsDanmakuLoading = state.IsLoading;
                    if (state.Items is { } items)
                    {
                        Danmaku.DanmakuCountText = items.Count > 0
                            ? string.Format(ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DanmakuCountTemplate), items.Count.ToString("N0"))
                            : ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DanmakuEmpty);
                        Danmaku.Initialize(items);
                    }
                });
            await _danmakuLoadSession.LoadAsync(aid, cid, segmentCount);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize danmaku.");
            IsDanmakuLoading = false;
            IsDanmakuControlVisible = false;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ReloadDanmakuAsync()
    {
        if (_isDanmakuClosed || Player is null || Window is null || Window.IsClosed || !Player.IsPlaybackInitialized || Danmaku is null)
        {
            return;
        }

        _danmakuLoadSession?.Cancel();
        Danmaku.ClearAll();
        await InitializeDanmakuAsync();
    }
}
