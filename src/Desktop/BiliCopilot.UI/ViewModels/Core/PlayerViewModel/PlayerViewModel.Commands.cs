// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Danmaku;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Player;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.MpvKernel.Core.Enums;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.Toolkits;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 播放器视图模型.
/// </summary>
public sealed partial class PlayerViewModel
{
    [RelayCommand]
    private void Back()
    {
        // Let the pointer/click handler finish before hiding its button or destroying its window.
        queue.TryEnqueue(() =>
        {
            if (IsSessionCurrent())
            {
                UseIntegrationOperation = false;
                CloseOrCollapse();
            }
        });
    }

    [RelayCommand]
    private void ToggleTopMost()
    {
        IsTopMost = !IsTopMost;
        Window?.SetTopMost(IsTopMost);
    }

    [RelayCommand]
    private async Task IncreaseVolumeAsync()
    {
        if (!await PreparePlaybackIntentAsync())
        {
            return;
        }

        if (Player is null)
        {
            return;
        }

        var newVolume = Math.Min(MaxVolume, Player.Volume + 5);
        IsVolumeChanging = true;
        LastVolumeChangingTime = DateTimeOffset.Now;
        CurrentVolume = newVolume;

        if (Math.Abs(newVolume - Player.Volume) >= 1)
        {
            await Client!.SetVolumeAsync(newVolume);
        }
    }

    [RelayCommand]
    private async Task DecreaseVolumeAsync()
    {
        if (!await PreparePlaybackIntentAsync())
        {
            return;
        }

        if (Player is null)
        {
            return;
        }

        var newVolume = Math.Max(0, Player.Volume - 5);
        IsVolumeChanging = true;
        LastVolumeChangingTime = DateTimeOffset.Now;
        CurrentVolume = newVolume;

        if (Math.Abs(newVolume - Player.Volume) >= 1)
        {
            await Client!.SetVolumeAsync(newVolume);
        }
    }

    [RelayCommand]
    private async Task IncreaseSpeedAsync()
    {
        if (!LiveCapabilities.SupportsSpeed || Player is null)
        {
            return;
        }

        var newSpeed = Math.Abs(Player.PlaybackRate - 0.1) < 0.01 ? 0.25 : Math.Min(3, Player.PlaybackRate + 0.25);
        if (Math.Abs(newSpeed - Player.PlaybackRate) > 0.01)
        {
            IsSpeedChanging = true;
            LastSpeedChangingTime = DateTimeOffset.Now;
            await ChangeSpeedAsync(newSpeed);
        }
    }

    [RelayCommand]
    private async Task DecreaseSpeedAsync()
    {
        if (!LiveCapabilities.SupportsSpeed || Player is null)
        {
            return;
        }

        var newSpeed = Math.Max(0.1, Player.PlaybackRate - 0.25);
        if (Math.Abs(newSpeed - Player.PlaybackRate) > 0.01)
        {
            IsSpeedChanging = true;
            LastSpeedChangingTime = DateTimeOffset.Now;
            await ChangeSpeedAsync(newSpeed);
        }
    }

    [RelayCommand]
    private async Task BackToDefaultModeAsync()
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        if ((IsConnecting || Player.IsLoading) && Window is not null)
        {
            var presenterKind = Window.GetWindow().Presenter.Kind;
            if (presenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
            {
                Window.ExitFullScreen();
            }
            else if (presenterKind == Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay)
            {
                Window.ExitCompactOverlay();
            }
        }

        if (IsExtraPanelVisible)
        {
            IsExtraPanelVisible = false;
            return;
        }

        if (Player.IsFullScreen)
        {
            await Client!.SetFullScreenStateAsync(false);
        }
        else if (Player.IsCompactOverlay)
        {
            await Client!.SetCompactOverlayStateAsync(false);
        }
    }

    [RelayCommand]
    private Task SkipBackwardAsync()
    {
        var backwardSeconds = IsAudioOnly ? ListeningPreferences.Current.BackwardSeconds : SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.StepBackwardSecond, 10d);
        IsProgressChanging = true;
        LastProgressChangingTime = DateTimeOffset.Now;
        return ChangePositionAsync(Math.Max(Player.Position - backwardSeconds, 0));
    }

    [RelayCommand]
    private Task SkipForwardAsync()
    {
        var forwardSeconds = IsAudioOnly ? ListeningPreferences.Current.ForwardSeconds : SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.StepForwardSecond, 10d);
        IsProgressChanging = true;
        LastProgressChangingTime = DateTimeOffset.Now;
        return ChangePositionAsync(Math.Min(Player.Position + forwardSeconds, Player.Duration - 1));
    }

    /// <summary>
    /// 跳转到指定秒数.
    /// </summary>
    /// <param name="seconds">目标秒数.</param>
    /// <returns><see cref="Task"/>.</returns>
    [RelayCommand]
    private Task SeekToTimestampAsync(double seconds)
        => ChangePositionAsync(seconds);

    /// <summary>
    /// 改变音量.
    /// </summary>
    /// <returns><see cref="Task"/>.</returns>
    public async Task ChangeVolumeAsync(double volume)
    {
        if (!await PreparePlaybackIntentAsync())
        {
            return;
        }

        if (Player is null || volume < 0)
        {
            return;
        }

        IsVolumeChanging = true;
        LastVolumeChangingTime = DateTimeOffset.Now;
        CurrentVolume = volume;

        if (Math.Abs(Player.Volume - volume) >= 1)
        {
            await Client!.SetVolumeAsync(volume);
        }
    }

    private ListeningStart _listeningStart;

    private void OnListeningStartTimeout(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (sender == _listeningStartTimer)
        {
            FinishListeningStart();
        }
    }

    partial void OnErrorMessageChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            FinishListeningStart();
        }
    }

    private void FinishListeningStart()
    {
        if (_listeningStartTimer is { } timer)
        {
            _listeningStartTimer = null;
            timer.Stop();
            timer.Tick -= OnListeningStartTimeout;
            OnPropertyChanged(nameof(IsListeningBusy));
            UpdateSystemPlaybackStatus();
        }
    }

    [RelayCommand]
    private async Task PlayPauseAsync()
    {
        if (IsAudioOnly && Player is { PlaybackState: MpvPlayerState.Paused or MpvPlayerState.End or MpvPlayerState.Idle })
        {
            if (_listeningStartTimer is not null)
            {
                return;
            }

            _listeningStart = new ListeningStart(Player.Position);
            _listeningStartTimer = queue.CreateTimer();
            _listeningStartTimer.Interval = ListeningStart.Timeout;
            _listeningStartTimer.IsRepeating = false;
            _listeningStartTimer.Tick += OnListeningStartTimeout;
            _listeningStartTimer.Start();
            OnPropertyChanged(nameof(IsListeningBusy));
            UpdateSystemPlaybackStatus();
        }

        var requested = false;
        try
        {
            requested = await TogglePlaybackAsync();
        }
        finally
        {
            if (!requested)
            {
                FinishListeningStart();
            }
        }
    }

    private async Task<bool> TogglePlaybackAsync()
    {
        if (!await PreparePlaybackIntentAsync(changesPause: true))
        {
            return false;
        }

        if (Player is null)
        {
            return false;
        }

        // #227：断流后 mpv 处于 Idle，先判断是否走 loadfile 恢复，再走常规 Idle 早退。
        if (LongPauseResumeDecision.ShouldResumeViaLoadfile(
            Player.PlaybackState, IsSeveredByLongPause, LongPausePendingResumePosition)
            && await ResumeFromLongPauseAsync())
        {
            return true;
        }

        if (Player.PlaybackState == MpvPlayerState.Idle)
        {
            return false;
        }

        if (Player.PlaybackState == MpvPlayerState.Playing)
        {
            await Client!.PauseAsync();
        }
        else if (!IsPlaybackCommandBlocked())
        {
            if (Player.IsStopped)
            {
                await Player.ReplayAsync();
                return true;
            }

            return (await Client!.ResumeAsync()).IsSuccess;
        }

        return false;
    }

    [RelayCommand]
    private async Task ToggleFullScreenAsync()
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        IsExtraPanelVisible = false;
        var entering = !Player.IsFullScreen;
        await Client!.SetFullScreenStateAsync(entering);
        PersistPresenterMode(entering ? PlayerPresenterMode.FullScreen : PlayerPresenterMode.Default);
    }

    [RelayCommand]
    private async Task ToggleCompactOverlayAsync()
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        IsExtraPanelVisible = false;
        var entering = !Player.IsCompactOverlay;
        await Client!.SetCompactOverlayStateAsync(entering);
        PersistPresenterMode(entering ? PlayerPresenterMode.CompactOverlay : PlayerPresenterMode.Default);
    }

    // 记录用户手动选择的窗口模式，供“记忆上次”启动偏好读取。
    private void PersistPresenterMode(PlayerPresenterMode mode)
        => SettingsToolkit.WriteLocalSetting(IsAudioOnly ? SettingNames.LastListeningPresenterMode : SettingNames.LastPlayerPresenterMode, mode);

    [RelayCommand]
    private Task PlayNextAsync(bool? keepMinimized)
        => PlayAdjacentAsync(1, keepMinimized == true);

    [RelayCommand]
    private Task PlayPreviousAsync(bool? keepMinimized)
        => PlayAdjacentAsync(-1, keepMinimized == true);

    private async Task PlayAdjacentAsync(int direction, bool keepMinimized)
    {
        if (HasPlaylist && Connector is not VideoConnectorViewModel)
        {
            await PlayPlaylistItemAsync(GetAdjacentPlaylistItem(direction), keepMinimized);
            return;
        }

        if (Connector is not { } connector || !await PreparePlaybackIntentAsync())
        {
            return;
        }

        await Client!.PauseAsync();
        await Client!.StopAsync();
        await Task.Delay(500);
        if (IsConnecting || (DateTimeOffset.Now - _lastPlayNextOrPrevTime) < TimeSpan.FromSeconds(1))
        {
            return;
        }

        _lastPlayNextOrPrevTime = DateTimeOffset.Now;
        if (connector.GetAdjacentMedia(direction) is { } snapshot)
        {
            if (keepMinimized)
            {
                _ = InitializePlaybackAsync(snapshot, keepMinimized: true);
            }
            else
            {
                InitializeCommand.Execute(snapshot);
            }
        }
    }

    [RelayCommand]
    private async Task TripleSpeedAsync()
    {
        if (!LiveCapabilities.SupportsSpeed || Player is null || !Player.IsPlaying)
        {
            return;
        }

        _lastSpeed = Player.PlaybackRate;
        IsHoldingSpeedChanging = true;
        if (!await ChangeSpeedAsync(SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.TempPlaybackRate, 2d)))
        {
            return;
        }
        LastSpeedChangingTime = DateTimeOffset.Now;
        IsSpeedChanging = true;
        _tripleTimer!.Start();
    }

    [RelayCommand]
    private async Task RestoreSpeedAsync()
    {
        if (!LiveCapabilities.SupportsSpeed || Player is null)
        {
            return;
        }

        await EndSpeedHoldAsync();
    }

    private Task<bool> EndSpeedHoldAsync()
    {
        var restore = ShouldRestoreHeldSpeed(IsHoldingSpeedChanging, _lastSpeed, Player.PlaybackRate);
        IsHoldingSpeedChanging = false;
        _tripleTimer?.Stop();
        return restore ? ChangeSpeedAsync(_lastSpeed) : Task.FromResult(true);
    }

    [RelayCommand]
    private async Task ResetSubtitlePositionAsync()
    {
        if (Player != null && !IsPlaybackCommandBlocked())
        {
            SubtitlePosition = IsVerticalScreen ? _verticalSubtitlePosition : _horizontalSubtitlePosition;
            await Client.SetSubtitlePositionAsync(Convert.ToInt32(SubtitlePosition));
        }
    }

    [RelayCommand]
    private async Task ChangeSubtitlePositionAsync(double position)
    {
        if (Player != null && !IsPlaybackCommandBlocked() && Math.Abs(SubtitlePosition - position) >= 1)
        {
            if (IsVerticalScreen)
            {
                _verticalSubtitlePosition = position;
            }
            else
            {
                _horizontalSubtitlePosition = position;
            }

            SubtitlePosition = position;
            await Client.SetSubtitlePositionAsync(Convert.ToInt32(position));
        }
    }

    [RelayCommand]
    private async Task ReloadFontsAsync()
    {
        if (Fonts.Count > 0)
        {
            return;
        }

        var fonts = await FontCatalog.GetFontsAsync(this.Get<IFontToolkit>());
        if (Fonts.Count > 0)
        {
            return;
        }

        foreach (var item in fonts)
        {
            Fonts.Add(item);
        }

        var localFont = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.SubtitleFontFamily, "Segoe UI");
        if (!Fonts.Select(p => p.LocalName).Contains(localFont))
        {
            Fonts.Add(new SystemFont { LocalName = localFont, EngName = localFont });
        }

        await ChangeSubtitleFontFamilyCommand.ExecuteAsync(localFont);
    }

    [RelayCommand]
    private async Task ChangeSubtitleFontSizeAsync(double fontSize)
    {
        if (Player != null && !IsPlaybackCommandBlocked() && Math.Abs(SubtitleFontSize - fontSize) >= 1)
        {
            SubtitleFontSize = fontSize;
            SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.SubtitleFontSize, fontSize);
            await Client.SetSubtitleFontSizeAsync(Convert.ToInt32(fontSize));
        }
    }

    [RelayCommand]
    private async Task ChangeSubtitleFontFamilyAsync(string font)
    {
        if (Player != null && !IsPlaybackCommandBlocked() && !string.IsNullOrEmpty(font) && SubtitleFontFamily != font && Window?.IsClosed == false)
        {
            SubtitleFontFamily = font;
            SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.SubtitleFontFamily, font);
            await Client.SetSubtitleFontFamilyAsync(font);
        }
    }

    [RelayCommand]
    private async Task SwitchToPreviousChapterAsync()
    {
        if (Player is null || Player.PlaybackState == MpvPlayerState.Idle)
        {
            return;
        }

        var lastSelectedChapter = Chapters.LastOrDefault(p => p.IsPlayed && !p.IsPlaying);
        if (lastSelectedChapter is null)
        {
            return;
        }

        await ChangePositionAsync(lastSelectedChapter.Position);
    }

    [RelayCommand]
    private async Task SwitchToNextChapterAsync()
    {
        if (Player is null || Player.PlaybackState == MpvPlayerState.Idle)
        {
            return;
        }

        var nextSelectedChapter = Chapters.FirstOrDefault(p => !p.IsPlayed && !p.IsPlaying);
        if (nextSelectedChapter is null)
        {
            return;
        }

        await ChangePositionAsync(nextSelectedChapter.Position);
    }

    [RelayCommand]
    private async Task SendKeyAsync(string key)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            await Client!.SendKeyPressAsync(key);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, $"Failed to send key: {key}");
        }
    }

    [RelayCommand]
    private async Task ToggleStatsOverlayAsync()
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            await Client!.ToggleStatsOverlayAsync();
            IsStatsOverlayShown = !IsStatsOverlayShown;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to toggle stats overlay.");
        }
    }

    [RelayCommand]
    private async Task SetSubtitleDelaySecondsAsync(double seconds)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            await Client!.SetSubtitleDelaySecondsAsync(seconds);
            SubtitleDelaySeconds = seconds;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set subtitle delay failed");
        }
    }

    [RelayCommand]
    private async Task ToggleSubtitleEnabledAsync()
    {
        if (IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            if (IsDownloadedPlayback)
            {
                await ApplyDownloadedSubtitleAsync();
                return;
            }

            if (!IsSubtitleEnabled)
            {
                // 卸载当前字幕轨并清空列表勾选，但保留本次会话记住的轨，供重新开启时恢复。
                await Client.SetSubtitleTrackAsync(default);
                ClearSubtitleSelection();
                return;
            }

            SelectSubtitleByPreference();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "切换字幕开关失败");
        }
    }

    [RelayCommand]
    private void HideNextTip()
        => RequestHideNextTip?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task TogglePanscanAsync()
    {
        if (IsPlaybackCommandBlocked())
        {
            return;
        }

        var v = UsingPanscan ? 0 : 1;
        UsingPanscan = !UsingPanscan;
        try
        {
            await Client!.SetPanscanAsync(v);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set panscan failed");
        }
    }

    [RelayCommand]
    private async Task ToggleMuteStateAsync()
    {
        if (!await PreparePlaybackIntentAsync())
        {
            return;
        }

        if (Player is null || Client is null)
        {
            return;
        }

        // 用户在静音片段播放期间手动切换静音时，尊重用户的选择，
        // 控制器不会再自动静音或恢复.
        _sponsorBlockController.NotifyUserMuteChanged();
        IsMute = !IsMute;
        await Client.SetMuteAsync(IsMute);
    }

    [RelayCommand]
    private async Task CopyPlayUrlAsync()
    {
        if (_sourceResolver is null)
        {
            return;
        }

        // 中转模式下源地址是回环地址，对用户没有意义；
        // 复制选择快照里的真实 CDN 地址（当前在用节点）。
        if (_sourceResolver.CurrentStreams is { } streams)
        {
            var directUrl = streams.Video?.Url ?? streams.Audio?.Url;
            if (!string.IsNullOrEmpty(directUrl))
            {
                var directPackage = new DataPackage();
                directPackage.SetText(directUrl);
                Clipboard.SetContent(directPackage);
                Window?.ShowTip(ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.Copied), InfoType.Success);
            }

            return;
        }

        var source = await _sourceResolver!.GetSourceAsync();
        if (!string.IsNullOrEmpty(source.Url))
        {
            var dp = new DataPackage();
            dp.SetText(source.Url);
            Clipboard.SetContent(dp);
            Window?.ShowTip(ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.Copied), InfoType.Success);
        }
    }

    [RelayCommand]
    private async Task TakeScreenshotAsync()
    {
        if (Player?.IsPlaybackInitialized != true || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            var fileName = DateTimeOffset.Now.ToString("yyyy-MM-dd-HH-mm-ss") + ".png";
            var customScreenshotFolderPath = SettingsToolkit.ReadLocalSetting(SettingNames.CustomScreenshotFolderPath, string.Empty);
            if (string.IsNullOrEmpty(customScreenshotFolderPath) || !Directory.Exists(customScreenshotFolderPath))
            {
                customScreenshotFolderPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Bili screenshots");
            }

            if (!Directory.Exists(customScreenshotFolderPath))
            {
                Directory.CreateDirectory(customScreenshotFolderPath);
            }

            var path = Path.Combine(customScreenshotFolderPath, fileName);
            await Client!.TakeScreenshotAsync(path);
            if (File.Exists(path))
            {
                var action = SettingsToolkit.ReadLocalSetting(SettingNames.ScreenshotAction, ScreenshotAction.Open);
                if (action == ScreenshotAction.None)
                {
                    return;
                }

                var file = await StorageFile.GetFileFromPathAsync(path);
                if (action == ScreenshotAction.Copy)
                {
                    var dp = new DataPackage();
                    dp.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
                    Clipboard.SetContent(dp);
                    Window?.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.Copied), InfoType.Success);
                }
                else if (action == ScreenshotAction.Open)
                {
                    await Launcher.LaunchFileAsync(file).AsTask();
                }
            }
        }
        catch (Exception)
        {

            throw;
        }
    }

    [RelayCommand]
    private async Task SendDanmakuAsync()
    {
        if (IsDownloadedPlayback || !await PreparePlaybackIntentAsync())
        {
            return;
        }

        if (Player is null || IsConnecting || IsDanmakuLoading)
        {
            return;
        }

        try
        {
            await Client.PauseAsync();
            var dialog = new DanmakuSendDialog(DanmakuSend)
            {
                XamlRoot = Window!.XamlRoot,
            };
            IsPopupVisible = true;
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                var input = dialog.GetInputText();
                if (!string.IsNullOrEmpty(input))
                {
                    await SendDanmakuAtCurrentPositionAsync(input);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Send danmaku failed");
            Window.ShowTip(ex.Message, InfoType.Error);
        }

        IsPopupVisible = false;
        if (!IsPlaybackCommandBlocked())
        {
            await Client.ResumeAsync();
        }
    }

    internal async Task<bool> TrySendInlineDanmakuAsync(string text)
    {
        try
        {
            if (IsDownloadedPlayback || !await PreparePlaybackIntentAsync() || Player is null || IsConnecting || IsDanmakuLoading)
            {
                return false;
            }

            return await SendDanmakuAtCurrentPositionAsync(text);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Send danmaku failed");
            Window?.ShowTip(ex.Message, InfoType.Error);
            return false;
        }
    }

    private async Task<bool> SendDanmakuAtCurrentPositionAsync(string text)
    {
        var isCurrent = CapturePlaybackValidity();
        var sentColor = await DanmakuSend.SendDanmakuAsync(text, Convert.ToInt32(Player.Position));
        if (isCurrent())
        {
            if (sentColor is { } color)
            {
                var argb = ArgbColorUtility.ToArgb(color);
                Danmaku.AddDanmaku(text, argb);
            }
            else
            {
                Window?.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.FailedToSendMessage), InfoType.Error);
            }
        }

        return sentColor.HasValue;
    }

    [RelayCommand]
    private async Task ChangeAnime4KModeAsync(Anime4KMode mode)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            Anime4KMode = mode;
            await Client!.SetShadersAsync(GetCombinedShaders());
            CheckClearShaderEnabled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set Anime4K mode failed");
        }
    }

    [RelayCommand]
    private async Task ChangeArtCNNModeAsync(ArtCNNMode mode)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            ArtCNNMode = mode;
            await Client!.SetShadersAsync(GetCombinedShaders());
            CheckClearShaderEnabled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set ArtCNN mode failed");
        }
    }

    [RelayCommand]
    private async Task ChangeNnedi3ModeAsync(Nnedi3Mode mode)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            Nnedi3Mode = mode;
            await Client!.SetShadersAsync(GetCombinedShaders());
            CheckClearShaderEnabled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set NNEDI3 mode failed");
        }
    }

    [RelayCommand]
    private async Task ChangeRavuModeAsync(RavuMode mode)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            RavuMode = mode;
            await Client!.SetShadersAsync(GetCombinedShaders());
            CheckClearShaderEnabled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set RAVU mode failed");
        }
    }

    [RelayCommand]
    private async Task ChangeNvidiaVsrModeAsync(VsrScale scale)
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            VsrScale = scale;
            if (scale == VsrScale.None)
            {
                await Client!.SetNvidiaVsrAsync(false);
                // Restore the GPU context and hardware decode settings.
                var decodeType = SettingsToolkit.ReadLocalSetting(SettingNames.PreferDecode, PreferDecodeType.Auto);
                if (decodeType == PreferDecodeType.Auto)
                {
                    await Client.SetGpuContextAsync(GpuContextType.Auto);
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.Auto);
                }
                else if (decodeType == PreferDecodeType.D3D11)
                {
                    await Client.SetGpuContextAsync(GpuContextType.D3D11);
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.D3D11va);
                }
                else if (decodeType == PreferDecodeType.D3D12)
                {
                    await Client.SetGpuContextAsync(GpuContextType.D3D11);
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.D3D12vaCopy);
                }
                else if (decodeType == PreferDecodeType.NVDEC)
                {
                    await Client.SetGpuContextAsync(GpuContextType.D3D11);
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.Nvdec);
                }
                else if (decodeType == PreferDecodeType.Vulkan)
                {
                    await Client.SetGpuContextAsync(GpuContextType.WindowsVulkan);
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.Vulkan);
                }
                else if (decodeType == PreferDecodeType.Software)
                {
                    await Client.SetHardwareDecodeAsync(HardwareDecodeType.None);
                }
            }
            else
            {
                var scaleNumber = scale switch
                {
                    VsrScale.x1_5 => 1.5,
                    VsrScale.x2_0 => 2.0,
                    VsrScale.x3_0 => 3.0,
                    VsrScale.x4_0 => 4.0,
                    _ => 1.0,
                };

                // Ensure the GPU context and hardware decode are set correctly.
                await Client!.SetGpuContextAsync(GpuContextType.D3D11);
                await Client!.SetHardwareDecodeAsync(HardwareDecodeType.D3D11va);
                await Client!.SetNvidiaVsrAsync(true, scaleNumber);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Set Nvidia VSR scale failed");
        }
    }

    [RelayCommand]
    private async Task ClearShadersAsync()
    {
        if (Player is null || IsPlaybackCommandBlocked())
        {
            return;
        }

        try
        {
            await Client!.SetShadersAsync(Array.Empty<string>());
            Anime4KMode = Anime4KMode.None;
            ArtCNNMode = ArtCNNMode.None;
            Nnedi3Mode = Nnedi3Mode.None;
            RavuMode = RavuMode.None;
            CheckClearShaderEnabled();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Clear shaders failed");
        }
    }
}
