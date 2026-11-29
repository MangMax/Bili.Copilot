// Copyright (c) Bili Copilot. All rights reserved.

using System.Windows.Input;

namespace BiliCopilot.UI.Controls.Player;

public sealed partial class PlayerMediaWidget : UserControl
{
    public PlayerMediaWidget() => InitializeComponent();

    public static readonly DependencyProperty CoverProperty =
        DependencyProperty.Register(nameof(Cover), typeof(Uri), typeof(PlayerMediaWidget), new PropertyMetadata(null));

    public Uri? Cover
    {
        get => (Uri?)GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public static readonly DependencyProperty IsLoadingProperty =
        DependencyProperty.Register(nameof(IsLoading), typeof(bool), typeof(PlayerMediaWidget), new PropertyMetadata(false));

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public static readonly DependencyProperty OpenCommandProperty =
        DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(PlayerMediaWidget), new PropertyMetadata(null));

    public ICommand? OpenCommand
    {
        get => (ICommand?)GetValue(OpenCommandProperty);
        set => SetValue(OpenCommandProperty, value);
    }

    public static readonly DependencyProperty SubtitleProperty =
        DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(PlayerMediaWidget), new PropertyMetadata(null));

    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PlayerMediaWidget), new PropertyMetadata(null));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }
}
