// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.UI.Xaml.Media;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class TimelineHoverPreview : UserControl
{
    public TimelineHoverPreview()
    {
        InitializeComponent();
    }

    internal void SetSong(string time, string title)
    {
        TimeLabel.FontSize = 13;
        TimeLabel.MaxWidth = 260;
        TimeLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        TimeLabel.Text = $"{time}  ·  {title}";
    }

    internal void SetCaption(string time, string? chapter)
    {
        TimeLabel.Text = time;
        ChapterLabel.Text = chapter ?? string.Empty;
        ChapterLabel.Visibility = string.IsNullOrWhiteSpace(chapter) ? Visibility.Collapsed : Visibility.Visible;
        UpdateDetailsVisibility();
    }

    internal void SetMarker(string? label, Brush? brush)
    {
        MarkerLabel.Text = label ?? string.Empty;
        MarkerDot.Fill = brush;
        MarkerRow.Visibility = label is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateDetailsVisibility();
    }

    private void UpdateDetailsVisibility()
        => Details.Visibility = MarkerRow.Visibility == Visibility.Visible ? Visibility.Visible : ChapterLabel.Visibility;

    internal void SetFrame(ImageSource? frame)
    {
        FrameBrush.ImageSource = frame;
        Picture.Visibility = frame is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
