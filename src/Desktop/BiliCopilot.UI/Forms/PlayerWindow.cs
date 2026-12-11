using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Content;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Richasy.WinUIKernel.Share.Base;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.UI.WindowsAndMessaging;

namespace BiliCopilot.UI.Forms;

public sealed partial class PlayerWindow : IAsyncDisposable
{
    private const int WindowMinWidth = 480;
    private const int WindowMinHeight = 270;
    private readonly AppWindow _rootWindow;
    private readonly DesktopWindowXamlSource _xamlSource;
    private readonly CursorGrid _rootGrid;
    private readonly PlayerWindowPresentation _presentation;
    private readonly ILogger<PlayerWindow> _logger;
    private PlayerTaskbarToolbar? _taskbarToolbar;
    private HWND _videoHost;
    private Rect? _videoViewportPixels;
    private bool _captionControlsVisible = true;
    private InputActivationListener _inputActivationListener;
    private bool _xamlSourceDisposed;
    private bool _isFirstActivated = true;
    private Action<bool> _activeChangedAction;
    private int _activationEventVersion;

    public PlayerWindow()
    {
        _rootWindow = AppWindow.Create();
        _rootWindow.AssociateWithDispatcherQueue(DispatcherQueue.GetForCurrentThread());
        _rootWindow.Destroying += OnWindowDestroying;

        _rootWindow.SetIcon("Assets/logo.ico");
        _rootWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        _rootWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        _rootWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        _rootWindow.TitleBar.ButtonHoverBackgroundColor = "#222222".ToColor();
        _rootWindow.TitleBar.ButtonPressedBackgroundColor = "#111111".ToColor();
        _rootWindow.TitleBar.ButtonForegroundColor = Colors.White;
        _rootWindow.TitleBar.ButtonHoverForegroundColor = Colors.White;
        _rootWindow.TitleBar.ButtonPressedForegroundColor = Colors.White;
        _rootWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        _rootGrid = new CursorGrid();
        _rootGrid.ActualThemeChanged += OnRootThemeChanged;
        UpdateWindowBorder();
        _xamlSource = new DesktopWindowXamlSource();
        _xamlSource.Initialize(_rootWindow.Id);
        _xamlSource.SiteBridge.ResizePolicy = ContentSizePolicy.ResizeContentToParentWindow;
        _xamlSource.Content = _rootGrid;

        _inputActivationListener = InputActivationListener.GetForWindowId(_rootWindow.Id);
        _inputActivationListener.InputActivationChanged += OnInputActivationChanged;

        ResetWindowMinSize();
        _logger = this.Get<ILogger<PlayerWindow>>();
        _ratio = new CompactOverlayRatio(SettingsToolkit.CompactOverlayRatio);
        _presentation = new(new PlayerWindowSurface(this, _logger), new PlayerWindowState(this),
            _ratio, _logger);
        _rootWindow.Changed += OnWindowChanged;
    }

    /// <summary>
    /// 对象是否已经被释放.
    /// </summary>
    public bool IsDisposed { get; private set; }

    /// <summary>
    /// 窗口是否已关闭.
    /// </summary>
    public bool IsClosed { get; private set; }

    /// <summary>
    /// 窗口大小改变事件.
    /// </summary>
    public event EventHandler<Size> SizeChanged;

    /// <summary>
    /// 窗口句柄.
    /// </summary>
    public IntPtr Handle => Win32Interop.GetWindowFromWindowId(_rootWindow.Id);

    internal void InitializeTaskbarPlayback(Action<PlayerTaskbarToolbar.PlaybackAction> onClick)
        => _taskbarToolbar = new(new(Handle), onClick);

    internal void UpdateTaskbarPlayback(PlayerTaskbarToolbar.PlaybackState state)
        => _taskbarToolbar?.Update(state);

    internal IntPtr VideoHandle
    {
        get
        {
            if (_videoHost.IsNull)
            {
                _videoHost = CreateVideoHost(new(Handle));
                ResizeVideoHost();
            }

            return (IntPtr)_videoHost;
        }
    }

    private static unsafe HWND CreateVideoHost(HWND parent)
    {
        fixed (char* className = "STATIC")
        {
            var host = PInvoke.CreateWindowEx(0, className, null,
                WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_CLIPCHILDREN,
                0, 0, 0, 0, parent, default, default, null);
            if (host.IsNull)
            {
                throw new System.ComponentModel.Win32Exception();
            }

            return host;
        }
    }

    internal void SetVideoViewport(Rect? pixelBounds)
    {
        if (_videoViewportPixels != pixelBounds)
        {
            _videoViewportPixels = pixelBounds;
            UpdateCaptionButtonForeground();
            ResizeVideoHost();
        }
    }

    private void ResizeVideoHost()
    {
        if (_videoHost.IsNull || IsClosed || IsDisposed)
        {
            return;
        }

        var fullScreen = _rootWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        var client = fullScreen ? _rootWindow.Size : _rootWindow.ClientSize;
        var bounds = _videoViewportPixels ?? new Rect(0, 0, client.Width, client.Height);
        var left = (int)Math.Floor(bounds.X);
        var top = (int)Math.Floor(bounds.Y);
        var width = Math.Min(client.Width, (int)Math.Ceiling(bounds.Right)) - left;
        var height = Math.Min(client.Height, (int)Math.Ceiling(bounds.Bottom)) - top;
        // mpv follows its parent HWND. Keep that host below the XAML island, which
        // provides the transparent controls and danmaku over the rendered video.
        PInvoke.SetWindowPos(_videoHost, new(1), left, top, Math.Max(1, width), Math.Max(1, height),
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    /// <summary>
    /// XAML 根元素.
    /// </summary>
    public XamlRoot? XamlRoot => _xamlSourceDisposed ? null : _xamlSource?.Content?.XamlRoot;

    internal bool IsTextInputFocused => XamlRoot is { } root && FocusManager.GetFocusedElement(root) is TextBox;

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (IsDisposed)
        {
            return ValueTask.CompletedTask;
        }

        _presentation.Close();
        _ratio.Dispose();
        IsDisposed = true;
        DisposeTaskbarPlayback();

        // Close the island while its HWND still exists: destroying the window first and
        // disposing the island afterwards faults inside CoreMessagingXP (stowed E_POINTER
        // 0x80004003 reported as 0xc000027b).
        DisposeXamlSource();

        if (_rootWindow != null)
        {
            _rootWindow.Changed -= OnWindowChanged;
            if (!IsClosed)
            {
                _rootWindow.Destroy();
            }
        }

        return ValueTask.CompletedTask;
    }

    private void DisposeXamlSource()
    {
        if (_xamlSourceDisposed)
        {
            return;
        }

        _xamlSourceDisposed = true;
        if (_rootGrid?.Children.FirstOrDefault() is PlayerOverlay overlay)
        {
            overlay.StopInputTimers();
        }

        // Detach the XAML tree before closing the island so no dispatcher callback reaches
        // content that is already being torn down.
        _xamlSource.Content = null;
        _xamlSource.Dispose();
    }

    /// <summary>
    /// 显示窗口，并返回它是否已恢复到前台.
    /// </summary>
    public bool Show(bool restorePosition = true)
    {
        if (IsClosed || IsDisposed)
        {
            return false;
        }

        if (_rootWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        var wasVisible = _rootWindow.IsVisible;
        _presentation.Show(restorePosition, activate: true);
        if (wasVisible)
        {
            ActivateWindow();
        }

        var isForeground = _rootWindow.IsVisible
            && !PInvoke.IsIconic(new(Handle))
            && PInvoke.GetForegroundWindow() == Handle;
        if (_isFirstActivated && _rootWindow.IsVisible)
        {
            SyncXamlSourceSize();
            if (isForeground)
            {
                PInvoke.SetFocus(new(Win32Interop.GetWindowFromWindowId(_xamlSource.SiteBridge.WindowId)));
                ResetFocus();
            }

            _isFirstActivated = false;
        }

        return isForeground;
    }

    private void ActivateWindow()
    {
        if (PInvoke.SetForegroundWindow(new(Handle)))
        {
            PInvoke.SetFocus(new(Handle));
        }
    }

    public void ShowTip(string message, InfoType type)
    {
        if (_rootGrid?.Children.FirstOrDefault() is PlayerOverlay overlay)
        {
            overlay.ShowTip(message, type);
        }
    }

    /// <summary>
    /// 设置标题栏按钮的可见性.
    /// </summary>
    /// <param name="isVisible"></param>
    public void SetCaptionButtonVisibility(bool isVisible)
    {
        _captionControlsVisible = isVisible;
        UpdateCaptionButtonForeground();
    }

    private void OnRootThemeChanged(FrameworkElement sender, object args)
    {
        UpdateCaptionButtonForeground();
        UpdateWindowBorder();
    }

    private unsafe void UpdateWindowBorder()
    {
        // 深色主题用接近 WinUI 默认窗口边框的灰色，浅色主题用白色（0xAARRGGBB）.
        var color = _rootGrid.ActualTheme == ElementTheme.Dark ? 0x00303030u : uint.MaxValue;
        _ = PInvoke.DwmSetWindowAttribute(new(Handle), DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &color, sizeof(uint));
    }

    private void UpdateCaptionButtonForeground()
    {
        if (IsClosed || IsDisposed || _xamlSourceDisposed)
        {
            return;
        }

        var useLightForeground = _videoViewportPixels.HasValue
            ? _rootGrid.ActualTheme == ElementTheme.Dark
            : _captionControlsVisible;
        _rootWindow.TitleBar.ButtonForegroundColor = useLightForeground ? Colors.White : "#111111".ToColor();
    }

    public void SetActiveAction(Action<bool> activeChangedAction)
        => _activeChangedAction = activeChangedAction;

    /// <summary>
    /// 隱藏光标.
    /// </summary>
    public void HideCursor()
        => _rootGrid?.HideCursor();

    /// <summary>
    /// 显示光标.
    /// </summary>
    public void ShowCursor()
        => _rootGrid?.ShowCursor();

    public Task EnterFullScreenAsync()
    {
        if (IsClosed || IsDisposed)
        {
            return Task.CompletedTask;
        }

        if (_rootWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
        {
            if (IsTopMost())
            {
                SetTopMost(false);
            }

            return _presentation.RequestModeAsync(WindowPresentationMode.FullScreen);
        }

        return Task.CompletedTask;
    }

    public void ExitFullScreen()
    {
        if (IsClosed || IsDisposed)
        {
            return;
        }

        if (_rootWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            _ = _presentation.RequestModeAsync(WindowPresentationMode.Ordinary);
        }
    }

    public Task EnterCompactOverlayAsync()
    {
        if (IsClosed || IsDisposed)
        {
            return Task.CompletedTask;
        }

        if (_rootWindow.Presenter.Kind != AppWindowPresenterKind.CompactOverlay)
        {
            if (IsTopMost())
            {
                SetTopMost(false);
            }

            return _presentation.RequestModeAsync(WindowPresentationMode.CompactOverlay);
        }

        return Task.CompletedTask;
    }

    public void ExitCompactOverlay()
    {
        if (IsClosed || IsDisposed)
        {
            return;
        }

        if (_rootWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            _ = _presentation.RequestModeAsync(WindowPresentationMode.Ordinary);
        }
    }

    /// <summary>
    /// 设置主题.
    /// </summary>
    /// <param name="theme">元素主题.</param>
    public void SetTheme(ElementTheme theme)
    {
        _rootGrid.RequestedTheme = theme;
    }

    /// <summary>
    /// 设置UI元素.
    /// </summary>
    /// <param name="element">UI元素.</param>
    public void SetUIElement(UIElement? element)
    {
        if (_rootGrid.Children.Count > 0)
        {
            _rootGrid.Children.Clear();
        }

        if (element is not null)
        {
            _rootGrid.Children.Add(element);
        }
    }

    /// <summary>获取窗口对象.</summary>
    public AppWindow GetWindow() => _rootWindow;

    private async void OnInputActivationChanged(InputActivationListener sender, InputActivationListenerActivationChangedEventArgs args)
    {
        var version = Interlocked.Increment(ref _activationEventVersion);
        // 延迟处理，避免打断正常的用户操作.
        await Task.Delay(400);
        if (IsClosed || IsDisposed)
        {
            return;
        }

        // 竞态防线：快速连续的激活/失活事件会各带一个 400ms 延迟并发悬挂，
        // 完成顺序未必是事件顺序——若失活的写入后落地，IsWindowDeactivated 永久卡真，
        // 透明遮罩矩形将吞掉视频区全部指针输入（键盘仍活的输入死区）。
        // 只允许最新一次事件落地；过期事件直接丢弃。
        if (version != Volatile.Read(ref _activationEventVersion))
        {
            return;
        }

        if (sender.State != InputActivationState.Deactivated)
        {
            ResetFocus();
        }

        _activeChangedAction?.Invoke(sender.State == InputActivationState.Activated);

        _presentation.RecoverOffscreenOrdinary();
    }

    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (IsClosed || IsDisposed)
        {
            return;
        }

        if (args.DidSizeChange || args.DidPresenterChange)
        {
            SyncXamlSourceSize();
            ResizeVideoHost();
        }

        // Initial geometry can change before Show; only the island needs those events.
        if (_isFirstActivated)
        {
            return;
        }

        if (args.DidSizeChange)
        {
            var size = _rootWindow.Presenter.Kind is AppWindowPresenterKind.FullScreen or AppWindowPresenterKind.CompactOverlay
                ? _rootWindow.Size
                : _rootWindow.ClientSize;
            SizeChanged?.Invoke(this, new Size(size.Width, size.Height));
        }

        if (args.DidSizeChange || args.DidVisibilityChange || args.DidPresenterChange)
        {
            _presentation.GeometryChanged();
        }

        if ((args.DidVisibilityChange || args.DidPresenterChange) && sender.IsVisible && !_presentation.IsChanging)
        {
            ResetFocus();
        }

        if (args.DidPresenterChange && sender.Presenter.Kind == AppWindowPresenterKind.Overlapped)
        {
            ResetWindowMinSize();
        }

        if (args.DidPositionChange)
        {
            _presentation.GeometryChanged();
        }
    }

    private void SyncXamlSourceSize()
    {
        if (_xamlSourceDisposed)
        {
            return;
        }

        var bridge = _xamlSource.SiteBridge;
        if (_rootWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            // The automatic resize can retain the client size sampled before the
            // presenter removes the non-client frame.
            bridge.ResizePolicy = ContentSizePolicy.None;
            var size = _rootWindow.Size;
            bridge.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, size.Width, size.Height));
        }
        else if (bridge.ResizePolicy != ContentSizePolicy.ResizeContentToParentWindow)
        {
            bridge.ResizePolicy = ContentSizePolicy.ResizeContentToParentWindow;
            var size = _rootWindow.ClientSize;
            bridge.MoveAndResize(new Windows.Graphics.RectInt32(0, 0, size.Width, size.Height));
        }
    }

    private void ResetWindowMinSize()
    {
        if (_rootWindow.Presenter.Kind == AppWindowPresenterKind.Overlapped)
        {
            var scale = XamlRoot?.RasterizationScale ?? 1d;
            (_rootWindow.Presenter as OverlappedPresenter)?.PreferredMinimumHeight = Convert.ToInt32(WindowMinHeight * scale);
            (_rootWindow.Presenter as OverlappedPresenter)?.PreferredMinimumWidth = Convert.ToInt32(WindowMinWidth * scale);
        }
    }

    private void OnWindowDestroying(AppWindow sender, object args)
    {
        _presentation.Close();
        IsClosed = true;
        DisposeTaskbarPlayback();
        _inputActivationListener.InputActivationChanged -= OnInputActivationChanged;
        _rootWindow.Destroying -= OnWindowDestroying;
        _rootWindow.Changed -= OnWindowChanged;
        _inputActivationListener = default;

        // An OS-initiated close reaches here before the HWND is gone; the island must not
        // outlive it or the next input dispatch faults in CoreMessagingXP.
        DisposeXamlSource();
    }

    private void DisposeTaskbarPlayback()
    {
        _taskbarToolbar?.Dispose();
        _taskbarToolbar = null;
    }

    internal void SetTopMost(bool isTopMost)
    {
        // 全屏和小窗模式下不处理置顶.
        if (_rootWindow.Presenter.Kind is AppWindowPresenterKind.FullScreen or AppWindowPresenterKind.CompactOverlay)
        {
            return;
        }

        PInvoke.SetWindowPos(new(Handle), isTopMost ? new(-1) : new(-2), 0, 0, 0, 0, SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
    }

    internal bool IsTopMost()
    {
        var style = PInvoke.GetWindowLong(new(Handle), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return (style & 0x00000008) != 0; // WS_EX_TOPMOST
    }

    public void ResetFocus()
    {
        DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (IsClosed || IsDisposed || _xamlSourceDisposed || _xamlSource is null || _xamlSource.SiteBridge is null || _rootGrid is null)
            {
                return;
            }

            PInvoke.SetFocus(new(Handle));
            PInvoke.SetFocus(new(Win32Interop.GetWindowFromWindowId(_xamlSource.SiteBridge.WindowId)));
            if (_rootGrid.Children.Count > 0)
            {
                var element = _rootGrid.Children[0] as FrameworkElement;
                element?.Focus(FocusState.Programmatic);
            }
        });
    }
}
