// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Player;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.ViewModels;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Storage;
using WinUIEx;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 应用视图模型.
/// </summary>
public sealed partial class AppViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AppViewModel"/> class.
    /// </summary>
    public AppViewModel(
        ILogger<AppViewModel> logger)
    {
        _logger = logger;
        // 播放会话的创建、登记与注销都收口在工厂里；视图模型只负责自己的原生资源。
        _playerSessions = new PlaybackSessionFactory<PlayerViewModel>(
            session =>
            {
                var player = this.Get<PlayerViewModel>();
                player.AttachSession(session);
                return player;
            },
            player => player.ReleaseSessionAsync(),
            player =>
            {
                Players.Add(player);
                player.PropertyChanged += OnListeningPlayerChanged;
                NotifyPlaybackActivityChanged();
            },
            player =>
            {
                var removed = _listeners.Remove(AccountSession.Find(player), player);
                player.PropertyChanged -= OnListeningPlayerChanged;
                Players.Remove(player);
                if (removed)
                {
                    ListeningSessionChanged?.Invoke(this, EventArgs.Empty);
                }
                _ = GlobalDependencies.Accounts.CollectRetiredAsync(AccountSession.Find(player));
                NotifyPlaybackActivityChanged();
            });
    }

    private readonly ListeningOwners<PlayerViewModel> _listeners = new();
    private readonly SemaphoreSlim _visorGate = new(1, 1);

    internal event EventHandler? ListeningSessionChanged;

    internal PlayerViewModel? FindListeningPlayer(AccountSession? account)
        => _listeners.Find(account) is { IsAudioOnly: true, IsSessionEnding: false, Connector: VideoConnectorViewModel or PgcConnectorViewModel } player
            ? player : null;

    internal bool OwnsListeningSession(PlayerViewModel player)
        => !player.IsSessionEnding && ReferenceEquals(_listeners.Find(AccountSession.Find(player)), player);

    internal void EndListening(PlayerViewModel player)
    {
        if (!_listeners.Remove(AccountSession.Find(player), player))
        {
            return;
        }

        ListeningSessionChanged?.Invoke(this, EventArgs.Empty);
        player.UseIntegrationOperation = false;
        player.Close();
    }

    private void OnListeningPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not PlayerViewModel player)
        {
            return;
        }

        if (e.PropertyName == nameof(PlayerViewModel.IsAudioOnly))
        {
            var account = AccountSession.Find(player);
            if (player.IsAudioOnly && !player.IsSessionEnding)
            {
                var previous = _listeners.Replace(account, player);
                if (previous is { IsAudioOnly: true, IsSessionEnding: false })
                {
                    _ = RetireListenerAsync(previous);
                }
            }
            else if (!_listeners.Remove(account, player))
            {
                return;
            }

            ListeningSessionChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (e.PropertyName is nameof(PlayerViewModel.IsListeningCollapsed) or nameof(PlayerViewModel.Connector)
            && OwnsListeningSession(player))
        {
            ListeningSessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task RetireListenerAsync(PlayerViewModel player)
    {
        try
        {
            await player.CloseSilentlyAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "释放上一收听会话失败");
        }
    }

    public bool IsMainWindowVisible()
    {
        var mainWindow = Windows.OfType<MainWindow>().FirstOrDefault();
        if (mainWindow is null)
        {
            return false;
        }

        return mainWindow.Visible && PInvoke.IsIconic(new(mainWindow.GetWindowHandle())) == false && mainWindow.AppWindow.IsVisible;
    }

    [RelayCommand]
    private static void Restart()
        => BiliCopilot.UI.App.Restart();

    [RelayCommand]
    private async Task InitializeExternalAsync()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;
        var identifier = architecture == Architecture.Arm64 ? "arm64" : "x64";
        var ffmpegFile = await StorageFile.GetFileFromApplicationUriAsync(new Uri($"ms-appx:///Assets/ffmpeg/{identifier}/ffmpeg.exe")).AsTask();
        FFmpegPath = ffmpegFile.Path;
    }

    [RelayCommand]
    private void HideAllWindows()
    {
        foreach (var wnd in Windows)
        {
            wnd.Hide();
        }
    }

    [RelayCommand]
    private async Task LaunchAsync()
    {
        _ = UpdateVisorScrollAccelerateAsync();

        // 清除所有之前的badges.
        //BadgeNotificationManager.Current.ClearBadge();
        if (GlobalDependencies.Accounts.Current is not null)
        {
            IsInitialLoading = true;
            ShowMainWindowAfterSignIn();
        }
        else
        {
            new StartupWindow().Activate();
        }
    }

    internal void ShowMainWindowAfterSignIn()
    {
        new MainWindow().Activate();
        InitializeExternalCommand.Execute(default);
    }

    [RelayCommand]
    private void ChangeTheme(ElementTheme theme)
    {
        foreach (var window in Windows)
        {
            (window.Content as FrameworkElement).RequestedTheme = theme;
        }

        foreach (var player in Players)
        {
            player.UpdateTheme(theme);
        }
    }

    /// <summary>
    /// 显示提示.
    /// </summary>
    /// <returns><see cref="Task"/>.</returns>
    [RelayCommand]
    private async Task ShowTipAsync((string, InfoType) data)
    {
        // 播放器窗口处于前台时优先在播放器内显示提示（播放器不走 XAML Window，不在 Windows 集合里）.
        var foreground = PInvoke.GetForegroundWindow();
        var activePlayer = Players.FirstOrDefault(player => player.Window is { IsClosed: false } window && foreground == new HWND(window.Handle));
        if (activePlayer?.Window is { } playerWindow)
        {
            playerWindow.ShowTip(data.Item1, data.Item2);
            return;
        }

        if (ActivatedWindow is ITipWindow tipWindow)
        {
            await tipWindow.ShowTipAsync(data.Item1, data.Item2);
        }
        else
        {
            var firstWindow = Windows.OfType<ITipWindow>().FirstOrDefault();
            if (firstWindow is not null)
            {
                await firstWindow.ShowTipAsync(data.Item1, data.Item2);
            }
        }
    }

    [RelayCommand]
    private async Task OpenPlayerAsync(MediaSnapshot snapshot)
    {
        if (IsClosed)
        {
            return;
        }

        var session = _playerSessions.Open();
        if (IsClosed)
        {
            // 开启会话后应用才进入退出流程：释放刚登记的会话，避免留下未初始化的播放器。
            await session.ReleaseAsync();
            return;
        }

        await session.Session.InitializeAsync(snapshot);
    }

    [RelayCommand]
    private async Task CheckGpuIsAmdAsync()
    {
        try
        {
            await Task.Run(() =>
            {
                // Initialize the process with required settings
                var processStartInfo = new ProcessStartInfo
                {
                    FileName = "wmic",
                    Arguments = "path win32_videocontroller get name",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };

                using (var process = new Process { StartInfo = processStartInfo })
                {
                    process.Start();
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();

                    // Process the output to check for AMD GPU
                    var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                    {
                        if (line.Contains("amd", StringComparison.CurrentCultureIgnoreCase))
                        {
                            IsAmdGpu = true;
                            break;
                        }
                    }
                }

                // Write local setting
                IsAmdGpu ??= false;
                SettingsToolkit.WriteLocalSetting(SettingNames.IsGpuChecked, true);
            });

            if (IsAmdGpu == true)
            {
                this.Get<Microsoft.UI.Dispatching.DispatcherQueue>().TryEnqueue(async () =>
                {
                    if (ActivatedWindow?.Content?.XamlRoot is not { } root)
                    {
                        return;
                    }

                    var dialog = new ContentDialog
                    {
                        Title = ResourceToolkit.GetLocalizedString(StringNames.Tip),
                        Content = ResourceToolkit.GetLocalizedString(StringNames.AmdGpuWarning),
                        XamlRoot = root,
                        CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Confirm),
                        DefaultButton = ContentDialogButton.Close,
                    };

                    await dialog.ShowAsync();
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "检查GPU类型时失败");
        }
    }

    /// <summary>
    /// 启动与开关变更按顺序发给 Visor，避免迟到的初始化重新启用加速。
    /// </summary>
    public async Task UpdateVisorScrollAccelerateAsync(bool? enabled = null)
    {
        await _visorGate.WaitAsync();
        try
        {
            var accelerate = enabled ?? SettingsToolkit.ReadLocalSetting(SettingNames.ScrollAccelerate, true);
            var processes = Process.GetProcessesByName("BiliCopilot.Visor");
            foreach (var process in processes)
            {
                process.Dispose();
            }

            if (processes.Length == 0)
            {
                if (!accelerate)
                {
                    return;
                }

                var identifier = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
                var servicePath = Path.Combine(Package.Current.InstalledPath, "Assets", "visor", identifier, "BiliCopilot.Visor.exe");
                if (!File.Exists(servicePath))
                {
                    _logger.LogWarning("BiliCopilot.Visor not found at {ServicePath}", servicePath);
                    return;
                }

                using var service = Process.Start(new ProcessStartInfo
                {
                    FileName = servicePath,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                });
            }

            var response = await VisorClient.InitializeAsync(expectedSpeed: 12, enabled: accelerate);
            if (response?.Success != true)
            {
                _logger.LogWarning("Failed to update Visor scroll acceleration: {Message}", response?.Message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update Visor scroll acceleration.");
        }
        finally
        {
            _visorGate.Release();
        }
    }

    partial void OnIsInitialLoadingChanged(bool value)
    {
        if (!value)
        {
            this.Get<NotificationViewModel>().Start();
            ((App)Application.Current).OpenPendingNotification();
        }
    }
}
