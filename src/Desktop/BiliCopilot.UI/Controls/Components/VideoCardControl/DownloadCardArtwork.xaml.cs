// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Components;

public sealed partial class DownloadCardArtwork : UserControl
{
    public static readonly DependencyProperty CoverProperty = DependencyProperty.Register(
        nameof(Cover), typeof(Uri), typeof(DownloadCardArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty TypeLabelsProperty = DependencyProperty.Register(
        nameof(TypeLabels), typeof(IReadOnlyList<string>), typeof(DownloadCardArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty QualityLabelProperty = DependencyProperty.Register(
        nameof(QualityLabel), typeof(string), typeof(DownloadCardArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty ContentLabelProperty = DependencyProperty.Register(
        nameof(ContentLabel), typeof(string), typeof(DownloadCardArtwork), new PropertyMetadata(null));

    public static readonly DependencyProperty IsMissingProperty = DependencyProperty.Register(
        nameof(IsMissing), typeof(bool), typeof(DownloadCardArtwork), new PropertyMetadata(false));

    public DownloadCardArtwork() => InitializeComponent();

    public Uri? Cover
    {
        get => (Uri?)GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public IReadOnlyList<string>? TypeLabels
    {
        get => (IReadOnlyList<string>?)GetValue(TypeLabelsProperty);
        set => SetValue(TypeLabelsProperty, value);
    }

    public string? QualityLabel
    {
        get => (string?)GetValue(QualityLabelProperty);
        set => SetValue(QualityLabelProperty, value);
    }

    public string? ContentLabel
    {
        get => (string?)GetValue(ContentLabelProperty);
        set => SetValue(ContentLabelProperty, value);
    }

    public bool IsMissing
    {
        get => (bool)GetValue(IsMissingProperty);
        set => SetValue(IsMissingProperty, value);
    }
}
