// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Dispatching;
using Richasy.WinUIKernel.Share.Base.Repeater;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 按列表的显示顺序定位播放项，交给虚拟化布局处理行距、列数及容器大小.
/// </summary>
internal static class PlayerSectionScroll
{
    internal static void Track<T>(FrameworkElement section, ScrollView view, Predicate<T> isCurrent)
    {
        var repeater = (AppRepeater)view.Content;
        Track(section, view, repeater, AppRepeater.ItemsSourceProperty, isCurrent, index =>
        {
            if (repeater.GetOrCreateElement(index) is { } target)
            {
                target.UpdateLayout();
                target.StartBringIntoView(Centered());
            }
        });
    }

    internal static Action TrackParts<T>(FrameworkElement section, ItemsView view, Predicate<T> isCurrent)
        => Track(section, view, view, ItemsView.ItemsSourceProperty, isCurrent, index =>
        {
            view.Select(index);
            view.StartBringItemIntoView(index, Centered());
        });

    private static Action Track<T>(FrameworkElement section, FrameworkElement view, FrameworkElement list,
        DependencyProperty sourceProperty, Predicate<T> isCurrent, Action<int> reveal)
    {
        var request = new PlaybackScrollRequest<T>(isCurrent);
        var queued = false;
        var token = list.RegisterPropertyChangedCallback(sourceProperty, (_, _) => Request());
        var visibilityToken = section.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Request());
        view.Unloaded += OnUnloaded;
        view.SizeChanged += OnSizeChanged;
        Request();
        return Request;

        void Request()
        {
            request.Request();
            QueueScroll();
        }

        void OnSizeChanged(object sender, SizeChangedEventArgs e) => QueueScroll();

        void QueueScroll()
        {
            if (!queued && request.IsPending && section.Visibility == Visibility.Visible)
            {
                queued = view.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Scroll);
            }
        }

        void Scroll()
        {
            queued = false;
            // ItemsView 的内部滚动视图要等模板应用后才能取得。
            var viewport = view as ScrollView ?? (view as ItemsView)?.ScrollView;
            var index = request.TakeIndex(
                list.GetValue(sourceProperty) as IReadOnlyList<T>,
                section.Visibility == Visibility.Visible && list.IsLoaded && viewport is { ViewportHeight: > 0, ViewportWidth: > 0 });
            if (index >= 0)
            {
                reveal(index);
            }
        }

        void OnUnloaded(object sender, RoutedEventArgs e)
        {
            request.Cancel();
            list.UnregisterPropertyChangedCallback(sourceProperty, token);
            section.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, visibilityToken);
            view.Unloaded -= OnUnloaded;
            view.SizeChanged -= OnSizeChanged;
        }
    }

    private static BringIntoViewOptions Centered() => new() { AnimationDesired = false, VerticalAlignmentRatio = 0.5 };
}
