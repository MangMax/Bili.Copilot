// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Input;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.Toolkits;
using Windows.Graphics;
using WinUIEx;

namespace BiliCopilot.UI.Forms;

/// <summary>
/// 主窗口.
/// </summary>
public sealed partial class MainWindow : WindowBase, ITipWindow
{
    private const int WindowMinWidth = 640;
    private const int WindowMinHeight = 480;
    private bool _isFirstActivated = true;
    private bool _forceClose;
    private bool _confirmingDownloads;
    private readonly InputNonClientPointerSource _moveSizeSource;
    private bool _inMoveSizeLoop;
    private InputKeyboardSource? _keyboardSource;
    private BackgroundPowerManager? _powerManager;
    private RootLayout RootLayout { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    public MainWindow()
    {
        InitializeComponent();
        _moveSizeSource = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        RootLayout = new RootLayout();
        AccountLayoutHost.Children.Add(RootLayout);
        SetTitleBar(RootLayout.GetMainTitleBar());
        Title = ResourceToolkit.GetLocalizedString(StringNames.AppName);
        this.SetIcon("Assets/logo.ico");
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        MinWidth = WindowMinWidth;
        MinHeight = WindowMinHeight;
        this.Get<AppViewModel>().Windows.Add(this);
        Activated += OnActivated;
        Closed += OnClosed;
        ((App)Application.Current).InitializeTrayLifecycle();
    }

    internal void ApplyAccountLayout(RootLayout layout)
    {
        var previous = RootLayout;
        layout.RestoreAccountRoute = previous.GetAccountRoute();
        layout.RequestedTheme = previous.RequestedTheme;
        AccountLayoutHost.Children.Clear();
        try
        {
            RootLayout = layout;
            AccountLayoutHost.Children.Add(layout);
            SetTitleBar(layout.GetMainTitleBar());
        }
        catch
        {
            AccountLayoutHost.Children.Clear();
            RootLayout = previous;
            AccountLayoutHost.Children.Add(previous);
            SetTitleBar(previous.GetMainTitleBar());
            throw;
        }

        previous.ReleaseAccountPages();
    }

    /// <inheritdoc/>
    public async Task ShowTipAsync(string text, InfoType type = InfoType.Error)
    {
        var popup = new TipPopup() { Text = text };
        TipContainer.Visibility = Visibility.Visible;
        TipContainer.Children.Add(popup);
        await popup.ShowAsync(type);
        TipContainer.Children.Remove(popup);
        TipContainer.Visibility = Visibility.Collapsed;
    }

    private static PointInt32 GetSavedWindowPosition()
    {
        var left = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowPositionLeft, 0);
        var top = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowPositionTop, 0);
        return new PointInt32(left, top);
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            this.Get<AppViewModel>().ActivatedWindow = this;
        }

        UpdateBackgroundPowerMode();

        if (!_isFirstActivated)
        {
            return;
        }

        MoveAndResize();
        var logger = this.Get<ILogger<App>>();
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("App version: {Version}", this.Get<IAppToolkit>().GetPackageVersion());
        }
        var localTheme = SettingsToolkit.ReadLocalSetting(SettingNames.AppTheme, ElementTheme.Default);
        this.Get<AppViewModel>().ChangeThemeCommand.Execute(localTheme);
        AppWindow.Changed += OnWindowChanged;
        _moveSizeSource.EnteredMoveSize += OnEnteredMoveSize;
        _moveSizeSource.ExitedMoveSize += OnExitedMoveSize;
        this.Get<AppViewModel>().PlaybackActivityChanged += OnPlaybackActivityChanged;
        _isFirstActivated = false;
    }

    internal void UnregisterEventHandlers()
    {
        Activated -= OnActivated;
        Closed -= OnClosed;
        AppWindow.Changed -= OnWindowChanged;
        _moveSizeSource.EnteredMoveSize -= OnEnteredMoveSize;
        _moveSizeSource.ExitedMoveSize -= OnExitedMoveSize;
        this.Get<AppViewModel>().PlaybackActivityChanged -= OnPlaybackActivityChanged;
        _powerManager?.Release();
        if (_keyboardSource is not null)
        {
            _keyboardSource.KeyUp -= OnWindowKeyUp;
            _keyboardSource = null;
        }
    }

    internal async Task<bool> ConfirmDownloadExitAsync()
    {
        if (_confirmingDownloads)
        {
            return false;
        }

        var downloads = this.Get<DownloadPageViewModel>();
        if (downloads.UnfinishedCount == 0)
        {
            return true;
        }

        _confirmingDownloads = true;
        try
        {
            ((App)Application.Current).TrayLifecycle?.Restore();
            var dialog = new ContentDialog
            {
                XamlRoot = RootLayout.XamlRoot,
                Title = ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueExit),
                Content = string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueExitDescription), downloads.UnfinishedCount),
                PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.DownloadQueuePauseAndContinue),
                CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Cancel),
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return false;
            }

            if (await downloads.PauseAndSaveAsync())
            {
                return true;
            }

            dialog.Content = ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueSaveFailed);
            dialog.PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.DownloadQueueExitAnyway);
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            this.Get<ILogger<App>>().LogWarning(ex, "无法确认下载任务，已取消退出");
            return false;
        }
        finally
        {
            _confirmingDownloads = false;
        }
    }

    internal async Task<bool> RequestExitAsync()
        => await ConfirmDownloadExitAsync() && await ExitAfterConfirmationAsync();

    internal async Task<bool> ExitAfterConfirmationAsync()
    {
        var app = (App)Application.Current;
        var appVM = this.Get<AppViewModel>();
        try
        {
            await app.TrayLifecycle!.ExitAsync(async () =>
            {
                appVM.IsClosed = true;
                // Even a synchronous save must let the canceled native close event return first.
                await Task.Yield();
                SaveCurrentWindowStats();
            }, async () =>
            {
                // CloseAsync includes an already running native-close cleanup.
                await Task.WhenAll(appVM.Players.ToArray().Select(player => player.CloseAsync()));
            }, () =>
            {
                app.ReleaseTrayResources();
                RootLayout.ViewModel.Back();
                foreach (var window in appVM.Windows.ToArray())
                {
                    if (window is not MainWindow)
                    {
                        window.Close();
                    }
                }

                appVM.Windows.Remove(this);
                UnregisterEventHandlers();
                Close();
                app.Exit();
            });

            return true;
        }
        catch (Exception ex)
        {
            this.Get<ILogger<App>>().LogError(ex, "退出应用时失败");
            return false;
        }
    }

    private async void OnClosed(object sender, WindowEventArgs e)
    {
        if (_forceClose)
        {
            // The unified exit failed; let the native close proceed so the window is not stuck.
            return;
        }

        // Window.Closed has no async deferral: cancel native destruction before any await.
        e.Handled = true;
        var appVM = this.Get<AppViewModel>();
        var app = (App)Application.Current;
        if (appVM.IsClosed)
        {
            return;
        }

        if (app.TrayLifecycle?.HandleClose() == true)
        {
            return;
        }

        if (appVM.Players.Any(player => player.WindowAccess.IsVisible))
        {
            appVM.HideAllWindowsCommand.Execute(default);
            return;
        }

        if (!await RequestExitAsync() && app.TrayLifecycle?.IsExiting == true)
        {
            _forceClose = true;
            Close();
        }
    }

    private void OnWindowKeyUp(InputKeyboardSource sender, KeyEventArgs args)
    {
        if (args.VirtualKey == Windows.System.VirtualKey.F && AppToolkit.IsOnlyCtrlPressed())
        {
            RootLayout.TryFocusSearchBox();
        }
    }

    private void MoveAndResize()
    {
        var (display, scale) = WindowPlacement.Restore(this, GetSavedWindowPosition(),
            SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowWidth, 1280d),
            SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowHeight, 760d));
        App.Current.Resources["MaxPageWidth"] = (display.OuterBounds.Height * 16 / 9 / scale) - 74;

        var isMaximized = SettingsToolkit.ReadLocalSetting(SettingNames.IsMainWindowMaximized, false);
        if (isMaximized)
        {
            (AppWindow.Presenter as OverlappedPresenter)?.Maximize();
        }
    }

    private void SaveCurrentWindowStats()
    {
        var left = AppWindow.Position.X;
        var top = AppWindow.Position.Y;
        var isMaximized = PInvoke.IsZoomed(new HWND(this.GetWindowHandle()));
        SettingsToolkit.WriteLocalSetting(SettingNames.IsMainWindowMaximized, (bool)isMaximized);

        if (!isMaximized)
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.MainWindowPositionLeft, left);
            SettingsToolkit.WriteLocalSetting(SettingNames.MainWindowPositionTop, top);

            if (Height >= WindowMinHeight && Width >= WindowMinWidth)
            {
                SettingsToolkit.WriteLocalSetting(SettingNames.MainWindowHeight, Height);
                SettingsToolkit.WriteLocalSetting(SettingNames.MainWindowWidth, Width);
            }
        }
    }

    private void OnEnteredMoveSize(InputNonClientPointerSource sender, EnteredMoveSizeEventArgs args)
        => _inMoveSizeLoop = true;

    private void OnExitedMoveSize(InputNonClientPointerSource sender, ExitedMoveSizeEventArgs args)
    {
        _inMoveSizeLoop = false;
        SaveCurrentWindowStats();
    }

    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        UpdateBackgroundPowerMode();
        if (!_inMoveSizeLoop && (args.DidSizeChange || args.DidPositionChange))
        {
            SaveCurrentWindowStats();
        }
    }

    private void OnPlaybackActivityChanged(object? sender, EventArgs args)
        => UpdateBackgroundPowerMode();

    /// <summary>
    /// 主窗口不可见或最小化且没有任何活动播放时，进程进入 Windows 效率模式；
    /// 恢复前台或开始播放（含后台听视频）立即退出.
    /// </summary>
    private void UpdateBackgroundPowerMode()
    {
        _powerManager ??= new BackgroundPowerManager(
            IsWindowForeground,
            () => this.Get<AppViewModel>().HasActivePlayback,
            enabled => PowerThrottlingToolkit.TrySetEfficiencyMode(enabled, this.Get<ILogger<App>>()),
            this.Get<ILogger<App>>());
        _powerManager.Update();
    }

    private bool IsWindowForeground()
        => AppWindow.IsVisible
            && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint((UIElement)sender);
        if (point.Properties.IsXButton1Pressed || point.Properties.IsXButton2Pressed)
        {
            e.Handled = true;
            if (RootLayout.ViewModel.IsOverlayOpen)
            {
                RootLayout.ViewModel.Back();
            }
        }
    }

    private void OnRootLayoutLoaded(object sender, RoutedEventArgs e)
    {
        if (_keyboardSource is null)
        {
            _keyboardSource = InputKeyboardSource.GetForIsland(RootLayout.XamlRoot?.ContentIsland);
            _keyboardSource.KeyUp += OnWindowKeyUp;
        }
    }

    private bool IsCursorInWindow()
    {
        var isSuccess = PInvoke.GetCursorPos(out var point);
        if (!isSuccess)
        {
            return false;
        }

        if (AppWindow is null || !AppWindow.IsVisible)
        {
            return false;
        }

        var handle = this.GetWindowHandle();
        isSuccess = PInvoke.GetClientRect(new(handle), out var clientRect);
        if (!isSuccess)
        {
            return false;
        }

        var lt = new System.Drawing.Point(clientRect.X, clientRect.Y);
        isSuccess = PInvoke.ClientToScreen(new(handle), ref lt);
        if (!isSuccess)
        {
            return false;
        }

        var rb = new System.Drawing.Point(clientRect.X + clientRect.Width, clientRect.Y + clientRect.Height);
        isSuccess = PInvoke.ClientToScreen(new(handle), ref rb);
        if (!isSuccess)
        {
            return false;
        }

        return point.X >= lt.X && point.X <= rb.X && point.Y >= lt.Y && point.Y <= rb.Y;
    }

    private bool IsForegroundWindow()
    {
        var handle = PInvoke.GetForegroundWindow();
        return handle.Equals(new(this.GetWindowHandle()));
    }
}
