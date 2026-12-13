// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 视频播放器分P部分.
/// </summary>
public sealed partial class VideoPartsSection : VideoPartsSectionBase
{
    private Action? _requestScroll;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoPartsSection"/> class.
    /// </summary>
    public VideoPartsSection()
    {
        InitializeComponent();
        View.Loaded += OnViewLoaded;
        View.Unloaded += OnViewUnloaded;
    }

    private void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        _requestScroll = PlayerSectionScroll.TrackParts<VideoPart>(this, View, part => part.Equals(ViewModel?.SelectedPart));
        ViewModel?.PropertyChanged += OnPartPropertyChanged;
        UpdatePartLayout();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        _requestScroll = null;
        ViewModel?.PropertyChanged -= OnPartPropertyChanged;
    }

    /// <inheritdoc/>
    protected override void OnViewModelChanged(VideoPlayerPartSectionDetailViewModel? oldValue, VideoPlayerPartSectionDetailViewModel? newValue)
    {
        oldValue?.PropertyChanged -= OnPartPropertyChanged;
        if (_requestScroll is not null)
        {
            newValue?.PropertyChanged += OnPartPropertyChanged;
            UpdatePartLayout();
        }
    }

    private void OnPartPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoPlayerPartSectionDetailViewModel.OnlyIndex))
        {
            UpdatePartLayout();
        }
        else if (e.PropertyName == nameof(VideoPlayerPartSectionDetailViewModel.SelectedPart))
        {
            _requestScroll?.Invoke();
        }
    }

    private void OnPartSelectionChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        if (IsLoaded && ViewModel is { } model && sender.SelectedItem is VideoPart part && !part.Equals(model.SelectedPart))
        {
            model.SelectPartCommand.Execute(part);
        }
    }

    private void UpdatePartLayout()
    {
        var onlyIndex = ViewModel?.OnlyIndex == true;
        View.Layout = onlyIndex ? IndexLayout : DefaultLayout;
        View.ItemTemplate = onlyIndex ? IndexTemplate : DefaultTemplate;
        _requestScroll?.Invoke();
    }
}

/// <summary>
/// 视频播放器分P部分.
/// </summary>
public abstract class VideoPartsSectionBase : LayoutUserControlBase<VideoPlayerPartSectionDetailViewModel>
{
}
