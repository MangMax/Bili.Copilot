// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// 骨架占位图.
/// </summary>
public sealed partial class ShimmerLayout : LayoutControlBase
{
    /// <summary>
    /// <see cref="IsActive"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(ShimmerLayout), new PropertyMetadata(default, OnIsActiveChanged));

    /// <summary>
    /// <see cref="EffectiveIsActive"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty EffectiveIsActiveProperty =
        DependencyProperty.Register(nameof(EffectiveIsActive), typeof(bool), typeof(ShimmerLayout), new PropertyMetadata(default));

    private long? _visibilityCallbackToken;

    /// <summary>
    /// Initializes a new instance of the <see cref="ShimmerLayout"/> class.
    /// </summary>
    public ShimmerLayout() => DefaultStyleKey = typeof(ShimmerLayout);

    /// <summary>
    /// 是否激活.
    /// </summary>
    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    /// <summary>
    /// 模板内 Shimmer 实际生效的激活状态：用户意图、已加载且可见三者同时满足才为真，
    /// 否则无限循环的合成动画会被停止，避免隐藏/卸载后继续占用合成线程.
    /// </summary>
    public bool EffectiveIsActive
    {
        get => (bool)GetValue(EffectiveIsActiveProperty);
        private set => SetValue(EffectiveIsActiveProperty, value);
    }

    private static void OnIsActiveChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        => ((ShimmerLayout)sender).UpdateEffectiveState();

    /// <inheritdoc/>
    protected override void OnControlLoaded()
    {
        if (_visibilityCallbackToken is null)
        {
            _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        }

        UpdateEffectiveState();
    }

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        if (_visibilityCallbackToken is { } token)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, token);
            _visibilityCallbackToken = null;
        }

        UpdateEffectiveState();
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
        => UpdateEffectiveState();

    private void UpdateEffectiveState()
        => EffectiveIsActive = IsActive && IsLoaded && Visibility == Visibility.Visible;
}
