// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.Player;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace BiliCopilot.UI.Forms;

public sealed partial class PlayerWindow
{
    private readonly PlayerWindowListeningKeys<VirtualKey> _listeningKeys = new(VirtualKey.Escape);

    internal void SetListeningLayout(ListeningMiniLayout? layout)
        => _presentation.SetListeningLayout(layout);

    internal bool DeferListeningKey(PlayerViewModel player, KeyEventArgs args, bool keyDown)
    {
        if (IsClosed || IsDisposed || !ReferenceEquals(player.Window, this) || XamlRoot is not { } root
            || _rootGrid.Children.FirstOrDefault() is not PlayerOverlay { CurrentListeningSurface: { IsLoaded: true } surface } overlay
            || !ReferenceEquals(overlay.ViewModel, player) || !ReferenceEquals(surface.ViewModel, player))
        {
            return true;
        }

        // 只跳过播放器的全局分发。保留 XAML 事件，让列表、按钮和输入框处理原始按键。
        var target = ListeningKeyTarget.Player;
        if (args.Handled || player.IsPopupVisible || player.IsExtraPanelVisible
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup =>
                popup.IsOpen && (popup.IsLightDismissEnabled || popup.Child is FlyoutPresenter or MenuFlyoutPresenter)))
        {
            target = ListeningKeyTarget.Control;
        }
        else if (surface.HasOpenDrawer || (surface.IsClean && args.VirtualKey == VirtualKey.Escape))
        {
            target = ListeningKeyTarget.Drawer;
        }
        else if (args.VirtualKey != VirtualKey.Escape && FocusOwnsListeningKey(root, args.VirtualKey))
        {
            target = ListeningKeyTarget.Control;
        }

        return keyDown
            ? _listeningKeys.DeferKeyDown(args.VirtualKey, target, args.KeyStatus.WasKeyDown)
            : _listeningKeys.DeferKeyUp(args.VirtualKey, target, surface.TryDismissLayer);
    }

    private static bool FocusOwnsListeningKey(XamlRoot root, VirtualKey key)
    {
        var navigation = key is VirtualKey.Space or VirtualKey.Left or VirtualKey.Right
            or VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown;
        for (var element = FocusManager.GetFocusedElement(root) as DependencyObject;
             element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is TextBox or RichEditBox or PasswordBox
                || (key == VirtualKey.Space && element is ButtonBase)
                || (navigation && element is RangeBase or SelectorBar or ScrollViewer or ScrollView or ItemsView or Selector))
            {
                return true;
            }
        }

        return false;
    }
}
