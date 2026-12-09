// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Components;

/// <summary>
/// Displays an indeterminate progress ring with a status message.
/// </summary>
public sealed partial class LoadingWidget : UserControl
{
    /// <summary>The status message dependency property.</summary>
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(LoadingWidget), new PropertyMetadata(string.Empty));

    /// <summary>The optional style for the border around the status message.</summary>
    public static readonly DependencyProperty TextBorderStyleProperty =
        DependencyProperty.Register(nameof(TextBorderStyle), typeof(Style), typeof(LoadingWidget), new PropertyMetadata(null));

    /// <summary>
    /// <see cref="IsAnimationActive"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty IsAnimationActiveProperty =
        DependencyProperty.Register(nameof(IsAnimationActive), typeof(bool), typeof(LoadingWidget), new PropertyMetadata(default));

    private long? _visibilityCallbackToken;

    /// <summary>Initializes a new instance of the <see cref="LoadingWidget"/> class.</summary>
    public LoadingWidget()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Gets or sets the status message.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>Gets or sets the style for the border around the status message.</summary>
    public Style? TextBorderStyle
    {
        get => (Style?)GetValue(TextBorderStyleProperty);
        set => SetValue(TextBorderStyleProperty, value);
    }

    /// <summary>
    /// 进度环动画是否激活：仅当控件可见且已加载时为真。
    /// 隐藏/卸载时无限循环动画必须停止，避免空转占用合成线程.
    /// </summary>
    public bool IsAnimationActive
    {
        get => (bool)GetValue(IsAnimationActiveProperty);
        private set => SetValue(IsAnimationActiveProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_visibilityCallbackToken is null)
        {
            _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityChanged);
        }

        UpdateAnimationState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_visibilityCallbackToken is { } token)
        {
            UnregisterPropertyChangedCallback(VisibilityProperty, token);
            _visibilityCallbackToken = null;
        }

        UpdateAnimationState();
    }

    private void OnVisibilityChanged(DependencyObject sender, DependencyProperty property)
        => UpdateAnimationState();

    private void UpdateAnimationState()
        => IsAnimationActive = IsLoaded && Visibility == Visibility.Visible;
}
