// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// A segmented selector with a shared moving selection background.
/// Items use their Tag as the caller's selection identity; no business commands live here.
/// </summary>
public sealed partial class SlidingTabBar : UserControl
{
    private bool _synchronizing;
    private bool _attached;
    private readonly UISettings _settings = new();
    private Rect? _target;
    private Storyboard? _transition;
    private bool _animateNextLayout;
    private XamlRoot? _root;
    private int _mountVersion;
    private int _lastSelectedIndex = -1;

    /// <summary>Initializes a new instance of the <see cref="SlidingTabBar"/> class.</summary>
    public SlidingTabBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Raised only for a user selection, never when synchronizing caller state.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Gets the selected item's identity.</summary>
    public object? SelectedItem => Selector.SelectedItem?.Tag;

    /// <summary>Replaces the available items and applies the caller's current selection.</summary>
    public void SetItems(IEnumerable<SelectorBarItem> items, object? selectedItem)
    {
        HideIndicator();
        _synchronizing = true;
        try
        {
            Selector.Items.Clear();
            foreach (var item in items)
            {
                Selector.Items.Add(item);
            }

            Select(selectedItem);
        }
        finally
        {
            _synchronizing = false;
            _lastSelectedIndex = PageTransitionPolicy.IndexOf(Selector.Items, Selector.SelectedItem);
        }
    }

    /// <summary>Synchronizes an external selection without echoing a user event.</summary>
    public void Select(object? selectedItem)
    {
        var previous = SelectedItem;
        var wasSynchronizing = _synchronizing;
        _synchronizing = true;
        try
        {
            Selector.SelectedItem = selectedItem is null
                ? null
                : Selector.Items.FirstOrDefault(item => ReferenceEquals(item.Tag, selectedItem));
        }
        finally
        {
            _synchronizing = wasSynchronizing;
        }

        if (!ReferenceEquals(previous, SelectedItem))
        {
            SelectionUpdated();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_attached)
        {
            return;
        }

        _attached = true;
        _mountVersion++;
        Selector.SelectionChanged += OnSelectionChanged;
        LayoutUpdated += OnLayoutUpdated;
        _settings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
        _root = XamlRoot;
        if (_root is not null)
        {
            _root.Changed += OnRootChanged;
        }

        UpdateIndicator(false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _attached = false;
        _mountVersion++;
        Selector.SelectionChanged -= OnSelectionChanged;
        LayoutUpdated -= OnLayoutUpdated;
        _settings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
        if (_root is not null)
        {
            _root.Changed -= OnRootChanged;
            _root = null;
        }

        HideIndicator();
        // An immediate remove/reinsert can deliver the old Unloaded after the new
        // Loaded. Release the old mount above, then attach to the live tree again.
        if (IsLoaded)
        {
            OnLoaded(this, e);
        }
    }

    private void OnSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_synchronizing)
        {
            return;
        }

        // 先记下旧序号：内容宿主的触发器会在 SelectionChanged 之后同步更新.
        var previousIndex = _lastSelectedIndex;
        SelectionUpdated();
        if (previousIndex >= 0 && _lastSelectedIndex >= 0 && previousIndex != _lastSelectedIndex)
        {
            PageTransitionSession.Publish(
                PageTransitionKind.Tab,
                previousIndex,
                _lastSelectedIndex,
                DateTimeOffset.Now);
        }

        if (sender.SelectedItem is not null)
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SelectionUpdated()
    {
        _animateNextLayout = _target is not null;
        _lastSelectedIndex = PageTransitionPolicy.IndexOf(Selector.Items, Selector.SelectedItem);
        if (_attached)
        {
            Selector.SelectedItem?.StartBringIntoView();
            UpdateIndicator(_animateNextLayout);
        }
    }

    private void OnLayoutUpdated(object? sender, object e)
    {
        UpdateScrollButtons();
        UpdateIndicator(_animateNextLayout);
    }

    private void OnScrollViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => UpdateScrollButtonStates();

    private void UpdateScrollButtons()
    {
        // The inner grid spans all three columns even when the arrows narrow the viewport.
        // Allow one physical pixel for independent layout rounding of the track and grid.
        var scale = _root?.RasterizationScale ?? 1;
        var width = ScrollArea.ActualWidth;
        var overflow = width > 0 && Math.Round(Track.ActualWidth * scale) > Math.Round(width * scale) + 1;
        var visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
        if (ScrollLeftButton.Visibility != visibility)
        {
            ScrollLeftButton.Visibility = visibility;
            ScrollRightButton.Visibility = visibility;
        }

        UpdateScrollButtonStates();
    }

    private void UpdateScrollButtonStates()
    {
        ScrollLeftButton.IsEnabled = Scroller.HorizontalOffset > 0;
        ScrollRightButton.IsEnabled = Scroller.HorizontalOffset < Scroller.ScrollableWidth;
    }

    private void OnScrollLeftClick(object sender, RoutedEventArgs e) => Scroll(-1);

    private void OnScrollRightClick(object sender, RoutedEventArgs e) => Scroll(1);

    // Animated ChangeView can snap back to the first tab when paging right after a left scroll.
    // Commit arrow paging immediately. The selection indicator animates independently.
    private void Scroll(int direction) => Scroller.ChangeView(
        Math.Clamp(Scroller.HorizontalOffset + (direction * Scroller.ViewportWidth), 0, Scroller.ScrollableWidth),
        null,
        null,
        disableAnimation: true);

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        HideIndicator();
        UpdateIndicator(false);
    }

    private void OnAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args)
    {
        var version = _mountVersion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_attached && version == _mountVersion)
            {
                HideIndicator();
                UpdateIndicator(false);
            }
        });
    }

    private void UpdateIndicator(bool animate)
    {
        var item = Selector.SelectedItem;
        if (!_attached || item is null || !Selector.Items.Contains(item) || item.ActualWidth <= 0 || item.ActualHeight <= 0)
        {
            HideIndicator();
            return;
        }

        var origin = item.TransformToVisual(Track).TransformPoint(default);
        var bounds = new Rect(origin.X, origin.Y, item.ActualWidth, item.ActualHeight);
        var halfPixel = 0.5 / (_root?.RasterizationScale ?? 1);
        if (_target is { } target
            && Math.Abs(target.X - bounds.X) < halfPixel
            && Math.Abs(target.Y - bounds.Y) < halfPixel
            && Math.Abs(target.Width - bounds.Width) < halfPixel
            && Math.Abs(target.Height - bounds.Height) < halfPixel)
        {
            return;
        }

        if (_target is null)
        {
            // Initial selection may be beyond the viewport when titles overflow.
            item.StartBringIntoView();
        }

        var canAnimate = animate && _target is not null && _settings.AnimationsEnabled;
        // Capture the current presentation values before releasing the previous animation.
        var from = canAnimate
            ? new Rect(IndicatorTranslation.X, IndicatorTranslation.Y, Indicator.Width, Indicator.Height)
            : bounds;
        _transition?.Stop();
        _transition = null;
        _target = bounds;
        _animateNextLayout = false;
        IndicatorTranslation.X = bounds.X;
        IndicatorTranslation.Y = bounds.Y;
        Indicator.Width = bounds.Width;
        Indicator.Height = bounds.Height;
        Indicator.Visibility = Visibility.Visible;
        if (!canAnimate)
        {
            return;
        }

        // No completion callbacks: interrupted or unloaded transitions cannot write stale state.
        _transition = new Storyboard();
        AddAnimation(IndicatorTranslation, "X", from.X, bounds.X);
        AddAnimation(IndicatorTranslation, "Y", from.Y, bounds.Y);
        AddAnimation(Indicator, "Width", from.Width, bounds.Width);
        AddAnimation(Indicator, "Height", from.Height, bounds.Height);
        _transition.Begin();
    }

    private void AddAnimation(DependencyObject target, string path, double from, double to)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, path);
        _transition!.Children.Add(animation);
    }

    private void HideIndicator()
    {
        _transition?.Stop();
        _transition = null;
        _target = null;
        _animateNextLayout = false;
        Indicator.Visibility = Visibility.Collapsed;
    }
}
