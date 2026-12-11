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
        => Ring.IsActive = IsLoaded && Visibility == Visibility.Visible;
}
