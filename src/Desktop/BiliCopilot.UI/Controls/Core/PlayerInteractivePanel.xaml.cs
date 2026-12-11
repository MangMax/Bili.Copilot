// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class PlayerInteractivePanel : PlayerControlBase
{
    private readonly DispatcherQueueTimer _tapTimer;
    private readonly DispatcherQueueTimer _holdTimer;
    private readonly DispatcherQueueTimer _tempControlTimer;
    private Point _startPoint;
    private InteractiveArea _interactiveArea;
    private double _totalDeltaX;
    private int _tapCount;
    private bool _isManipulating;
    private bool _isTouch;
    private bool _isLeftButton;
    private bool _isRightButton;
    private bool _isHolding;
    private bool _isInteractionActive;

    public PlayerInteractivePanel()
    {
        InitializeComponent();
        _tapTimer = DispatcherQueue.CreateTimer();
        _tapTimer.Interval = TimeSpan.FromMilliseconds(200);
        _tapTimer.Tick += OnTapTimerTick;
        _holdTimer = DispatcherQueue.CreateTimer();
        _holdTimer.Interval = TimeSpan.FromMilliseconds(500);
        _holdTimer.Tick += OnHoldTimerTick;
        _tempControlTimer = DispatcherQueue.CreateTimer();
        _tempControlTimer.Interval = TimeSpan.FromMilliseconds(500);
        _tempControlTimer.Tick += OnTempControlTimerTick;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        // The base detaches its lifecycle handlers on the first unload.
        Loaded += OnPanelLoaded;
        Unloaded += OnPanelUnloaded;
        PointerCaptureLost += OnPanelPointerCaptureLost;
    }

    internal static string GetPanscanText(bool usingPanscan)
        => usingPanscan ? ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.CancelCutBlackArea) : ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.CutBlackArea);

    protected override void OnPointerWheelChanged(PointerRoutedEventArgs e)
    {
        var distance = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (AppToolkit.NotModifierKeyPressed())
        {
            if (ViewModel?.Client is not null)
            {
                if (distance > 0)
                {
                    ViewModel.IncreaseVolumeCommand.Execute(default);
                }
                else if (distance < 0)
                {
                    ViewModel.DecreaseVolumeCommand.Execute(default);
                }
            }
        }
        else if (AppToolkit.IsOnlyCtrlPressed())
        {
            if (ViewModel?.Client is not null)
            {
                if (distance > 0)
                {
                    ViewModel.IncreaseSpeedCommand.Execute(default);
                }
                else if (distance < 0)
                {
                    ViewModel.DecreaseSpeedCommand.Execute(default);
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        // 点击弹幕输入框后焦点会永久滞留：XAML 不会因点击非可聚焦区域而移出焦点，
        // 之后空格/方向键等全部被 IsTextInputFocused 吞掉，快捷键整体失效。
        // 用户点击视频区即意味着结束输入。面板本身不接受焦点，Focus() 无效，
        // 只能把焦点导航到下一个可交互元素；Pointer 语义下不显示焦点框。
        if (XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is Microsoft.UI.Xaml.Controls.TextBox)
        {
            if (!Microsoft.UI.Xaml.Input.FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new Microsoft.UI.Xaml.Input.FindNextElementOptions { SearchRoot = root.Content }))
            {
                Microsoft.UI.Xaml.Input.FocusManager.TryMoveFocus(FocusNavigationDirection.Previous, new Microsoft.UI.Xaml.Input.FindNextElementOptions { SearchRoot = root.Content });
            }
        }

        CheckPointerType(e);
        _isLeftButton = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
                        point.Properties.IsLeftButtonPressed;
        _isRightButton = e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
                         point.Properties.IsRightButtonPressed;
        _startPoint = point.Position;
        var width = ActualWidth;
        var sideWidth = Math.Max(80, width / 5d);

        if (point.Position.X > width - sideWidth)
        {
            _interactiveArea = InteractiveArea.Aside;
        }
        else
        {
            _interactiveArea = InteractiveArea.Main;
        }

        _isHolding = false;
        if (!_isRightButton)
        {
            _holdTimer.Start();
        }

        CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (_isInteractionActive)
        {
            return;
        }

        _isInteractionActive = true;
        _tempControlTimer.Start();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isInteractionActive)
        {
            return;
        }

        _isInteractionActive = false;
        _tempControlTimer.Stop();
        CleanupInteractionState();
    }

    // 捕获可能因非释放路径丢失（窗口失活、presenter 切换、系统夺还）。
    // 只要捕获结束，手势状态就必须复位，否则面板会把后续的移动事件全部 Handled 掉，
    // 播放器窗口表现为悬停不唤起控制层、按钮点击无响应的输入死区。
    private void OnPanelPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        // 正常释放也会随后触发本事件：OnPointerReleased 已结清手势时这里没有未完成状态，
        // 直接返回。尤其不能碰 _isLeftButton/_tapCount，否则单击暂停永远等不到 tap 判定。
        if (!_isManipulating && !_isHolding && !_holdTimer.IsRunning)
        {
            return;
        }

        _holdTimer.Stop();
        if (_isHolding)
        {
            ViewModel?.RestoreSpeedCommand?.Execute(default);
            _isHolding = false;
        }

        if (ViewModel is not null && ViewModel.IsPreviewProgressChanging)
        {
            ViewModel.IsPreviewProgressChanging = false;
        }

        _isManipulating = false;
        _isLeftButton = false;
        _isRightButton = false;
        _tapCount = 0;
        _tapTimer.Stop();
        _totalDeltaX = 0;
        _startPoint = new(0, 0);
        _interactiveArea = InteractiveArea.None;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerRoutedEventArgs e)
    {
        if (PointerCaptures?.Any(p => p.PointerId == e.Pointer.PointerId) != true)
        {
            return;
        }

        CheckPointerType(e);
        var currentPoint = e.GetCurrentPoint(this);
        var deltaX = currentPoint.Position.X - _startPoint.X;
        var deltaY = currentPoint.Position.Y - _startPoint.Y;

        if (!_isManipulating && (Math.Abs(deltaX) > 5 || Math.Abs(deltaY) > 5))
        {
            _isManipulating = true;
            _tapTimer.Stop();
            _holdTimer.Stop();
            _tapCount = 0;
        }

        if (_isManipulating)
        {
            _totalDeltaX += deltaX;
            HandleManipulationUpdate(deltaX, deltaY);
            _startPoint = currentPoint.Position;
        }

        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        if (PointerCaptures?.Any(p => p.PointerId == e.Pointer.PointerId) != true)
        {
            return;
        }

        CheckPointerType(e);
        var currentPoint = e.GetCurrentPoint(this);
        var deltaX = currentPoint.Position.X - _startPoint.X;
        var deltaY = currentPoint.Position.Y - _startPoint.Y;

        _holdTimer.Stop();

        if (_isHolding)
        {
            ViewModel?.RestoreSpeedCommand?.Execute(default);
            _isHolding = false;
        }
        else if (!_isManipulating)
        {
            _tapCount++;
            if (_tapCount == 1)
            {
                _tapTimer.Start();
            }
        }
        else
        {
            HandleManipulationCompleted();
        }

        if (_isRightButton)
        {
            _isRightButton = false;
            if (!ViewModel!.IsConnecting && ViewModel.Player?.IsPlaybackInitialized == true)
            {
                FlyoutBase.GetAttachedFlyout(this).ShowAt(this, new FlyoutShowOptions
                {
                    Position = e.GetCurrentPoint(this).Position,
                });
            }
        }

        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnTempControlTimerTick(DispatcherQueueTimer sender, object args)
    {
        // ViewModel is a dependency property; even reading it after teardown can fail.
        if (!_isInteractionActive)
        {
            return;
        }

        if (ViewModel == null)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (ViewModel.IsVolumeChanging && now - ViewModel.LastVolumeChangingTime > TimeSpan.FromSeconds(2))
        {
            ViewModel.IsVolumeChanging = false;
        }

        if (ViewModel.IsProgressChanging && now - ViewModel.LastProgressChangingTime > TimeSpan.FromSeconds(2))
        {
            ViewModel.IsProgressChanging = false;
        }

        if (ViewModel.IsSpeedChanging && now - ViewModel.LastSpeedChangingTime > TimeSpan.FromSeconds(2))
        {
            ViewModel.IsSpeedChanging = false;
        }
    }

    private void OnHoldTimerTick(object sender, object e)
    {
        _holdTimer.Stop();
        if (ViewModel.IsLive)
        {
            // 直播没有倍速。
            return;
        }

        _isHolding = true;
        ViewModel.IsTouching = _isTouch;
        ViewModel?.TripleSpeedCommand?.Execute(default);
    }

    private async void OnTapTimerTick(object? sender, object? e)
    {
        _tapTimer.Stop();
        if (ViewModel.Client is null)
        {
            return;
        }

        if (_tapCount == 2)
        {
            if (_isTouch)
            {
                var state = ViewModel.Player.PlaybackState;
                if (state is Richasy.MpvKernel.Core.Enums.MpvPlayerState.Playing or Richasy.MpvKernel.Core.Enums.MpvPlayerState.Paused)
                {
                    await ViewModel.PlayPauseCommand.ExecuteAsync(default);
                }
            }
            else if (_isLeftButton)
            {
                ViewModel.ToggleFullScreenCommand.Execute(default);
            }
        }
        // 播完（IsEnd）不再把单击整体吞掉：停止态下单击走 PlayPauseAsync→ReplayAsync 重播，
        // 与键盘空格语义一致，否则黑屏之后用户没有任何指针恢复路径。
        else if (_tapCount == 1 && (!ViewModel.IsControlsVisible || (_startPoint.Y >= 50 && ActualHeight - _startPoint.Y >= 150)))
        {
            if (_isTouch)
            {
                ViewModel.IsControlsVisible = !ViewModel.IsControlsVisible;
                ViewModel.IsTouchControlsVisible = !ViewModel.IsTouchControlsVisible;
            }
            else if (_isLeftButton)
            {
                ViewModel.PlayPauseCommand.Execute(default);
            }
        }

        _tapCount = 0;
    }

    private async void HandleManipulationUpdate(double deltaX, double deltaY)
    {
        var viewModel = ViewModel;
        if (viewModel.IsLive && _interactiveArea == InteractiveArea.Main)
        {
            // 直播没有时间轴：主区域横拖不 seek；右侧音量手势仍保留。
            return;
        }

        var isCurrent = viewModel.CapturePlaybackValidity();
        switch (_interactiveArea)
        {
            case InteractiveArea.Main:
                {
                    if (Math.Abs(deltaX) > 2 && Math.Abs(deltaX) > Math.Abs(deltaY))
                    {
                        if (!await viewModel.PreparePlaybackIntentAsync() || !_isManipulating)
                        {
                            return;
                        }

                        if (viewModel.Player.PlaybackState == Richasy.MpvKernel.Core.Enums.MpvPlayerState.Playing)
                        {
                            await viewModel.Client!.PauseAsync();
                        }

                        if (!isCurrent() || !_isManipulating)
                        {
                            return;
                        }

                        var newPos = GetNewPosition();
                        if (newPos != null)
                        {
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (isCurrent() && _isManipulating)
                                {
                                    viewModel.IsPreviewProgressChanging = true;
                                    viewModel.IsControlsVisible = true;
                                    viewModel.PreviewPosition = newPos.Value;
                                }
                            });
                        }
                    }
                }

                break;
            case InteractiveArea.Aside:
                {
                    if (Math.Abs(deltaY) > 5 && Math.Abs(deltaY) > Math.Abs(deltaX))
                    {
                        var volumeChange = -deltaY / 10;
                        var currentVolume = viewModel.Player.Volume;
                        var newVolume = Math.Max(0, Math.Min(viewModel.MaxVolume, currentVolume + volumeChange));
                        await viewModel.ChangeVolumeAsync(newVolume);
                    }
                }

                break;
            default:
                break;
        }
    }

    private async void HandleManipulationCompleted()
    {
        if (ViewModel.IsLive && _interactiveArea == InteractiveArea.Main)
        {
            _startPoint = new(0, 0);
            _totalDeltaX = 0;
            _interactiveArea = InteractiveArea.None;
            _isManipulating = false;
            return;
        }

        if (_interactiveArea == InteractiveArea.Main && Math.Abs(_totalDeltaX) > 10)
        {
            var newPos = GetNewPosition();
            if (newPos.HasValue)
            {
                var viewModel = ViewModel;
                var isCurrent = viewModel.CapturePlaybackValidity();
                await viewModel.ChangePositionAsync(newPos.Value);
                if (isCurrent() && await viewModel.PreparePlaybackIntentAsync())
                {
                    await viewModel.Client!.ResumeAsync();
                }
            }
        }

        _startPoint = new(0, 0);
        _totalDeltaX = 0;
        _interactiveArea = InteractiveArea.None;
        _isManipulating = false;
    }

    private double? GetNewPosition()
    {
        var state = ViewModel.Player.PlaybackState;
        var isValidState = state is Richasy.MpvKernel.Core.Enums.MpvPlayerState.Playing or Richasy.MpvKernel.Core.Enums.MpvPlayerState.Paused;
        if (isValidState)
        {
            var duration = ViewModel.Player.Duration;
            var currentPosition = ViewModel.Player.Position;
            var newPosition = currentPosition + (_totalDeltaX / ActualWidth / 2 * duration);
            if (newPosition < 0)
            {
                newPosition = 0;
            }
            else if (newPosition > duration)
            {
                newPosition = duration - 0.1;
            }

            return newPosition;
        }

        return default;
    }

    /// <summary>
    /// 清理所有交互状态，防止状态残留
    /// </summary>
    private void CleanupInteractionState()
    {
        // 停止所有计时器
        _holdTimer.Stop();
        _tapTimer.Stop();

        // 如果正在倍速播放，恢复正常速度
        if (_isHolding)
        {
            ViewModel?.IsTouching = false;
            ViewModel?.RestoreSpeedCommand?.Execute(default);
            _isHolding = false;
        }

        // 如果正在预览进度，取消预览
        if (ViewModel is not null && ViewModel.IsPreviewProgressChanging)
        {
            ViewModel.IsPreviewProgressChanging = false;
        }

        // 重置所有状态变量
        _tapCount = 0;
        _isManipulating = false;
        _isLeftButton = false;
        _isRightButton = false;
        _isTouch = false;
        _totalDeltaX = 0;
        _startPoint = new(0, 0);
        _interactiveArea = InteractiveArea.None;
    }

    private void CheckPointerType(PointerRoutedEventArgs e)
        => _isTouch = e.Pointer.PointerDeviceType is Microsoft.UI.Input.PointerDeviceType.Touch or Microsoft.UI.Input.PointerDeviceType.Pen;

    /// <summary>
    /// Interactive area types.
    /// </summary>
    internal enum InteractiveArea
    {
        /// <summary>
        /// None.
        /// </summary>
        None,

        /// <summary>
        /// Main area.
        /// </summary>
        Main,

        /// <summary>
        /// Side area.
        /// </summary>
        Aside,
    }

    private void OnFlyoutOpened(object sender, object e)
    {
        ViewModel.IsPopupVisible = true;
        foreach (var item in Anime4KItem.Items.OfType<RadioMenuFlyoutItem>())
        {
            var tag = item.Tag.ToString();
            if (Enum.TryParse<Anime4KMode>(tag, out var mode))
            {
                item.IsChecked = ViewModel.Anime4KMode == mode;
            }
        }

        foreach (var item in ArtCNNItem.Items.OfType<RadioMenuFlyoutItem>())
        {
            var tag = item.Tag.ToString();
            if (Enum.TryParse<ArtCNNMode>(tag, out var mode))
            {
                item.IsChecked = ViewModel.ArtCNNMode == mode;
            }
        }

        foreach (var item in NNEDI3Item.Items.OfType<RadioMenuFlyoutItem>())
        {
            var tag = item.Tag.ToString();
            if (Enum.TryParse<Nnedi3Mode>(tag, out var mode))
            {
                item.IsChecked = ViewModel.Nnedi3Mode == mode;
            }
        }

        foreach (var item in RavuItem.Items.OfType<RadioMenuFlyoutItem>())
        {
            var tag = item.Tag.ToString();
            if (Enum.TryParse<RavuMode>(tag, out var mode))
            {
                item.IsChecked = ViewModel.RavuMode == mode;
            }
        }

        foreach (var item in NvidiaVsrItem.Items.OfType<RadioMenuFlyoutItem>())
        {
            var tag = item.Tag.ToString();
            if (Enum.TryParse<VsrScale>(tag, out var mode))
            {
                item.IsChecked = ViewModel.VsrScale == mode;
            }
        }
    }

    private void OnRowBarButtonClick(object sender, EventArgs e)
    {
        ContextMenu.Hide();
    }

    private void OnFlyoutClosed(object sender, object e)
    {
        ViewModel.IsPopupVisible = false;
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        var btn = sender as FrameworkElement;
        var point = btn!.TransformToVisual(this).TransformPoint(new Point(0, 0));
        FlyoutBase.GetAttachedFlyout(this).ShowAt(this, new FlyoutShowOptions
        {
            Position = point,
            Placement = FlyoutPlacementMode.Right,
        });
    }

    private void OnAnime4KItemClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)!.Tag.ToString();
        if (Enum.TryParse<Anime4KMode>(tag, out var mode))
        {
            ViewModel.ChangeAnime4KModeCommand.Execute(mode);
        }
    }

    private void OnArtCNNItemClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)!.Tag.ToString();
        if (Enum.TryParse<ArtCNNMode>(tag, out var mode))
        {
            ViewModel.ChangeArtCNNModeCommand.Execute(mode);
        }
    }

    private void OnNvidiaVsrItemClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)!.Tag.ToString();
        if (Enum.TryParse<VsrScale>(tag, out var mode))
        {
            ViewModel.ChangeNvidiaVsrModeCommand.Execute(mode);
        }
    }

    private void OnNNEDI3ItemClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)!.Tag.ToString();
        if (Enum.TryParse<Nnedi3Mode>(tag, out var mode))
        {
            ViewModel.ChangeNnedi3ModeCommand.Execute(mode);
        }
    }

    private void OnRavuItemClick(object sender, RoutedEventArgs e)
    {
        var tag = (sender as FrameworkElement)!.Tag.ToString();
        if (Enum.TryParse<RavuMode>(tag, out var mode))
        {
            ViewModel.ChangeRavuModeCommand.Execute(mode);
        }
    }
}
