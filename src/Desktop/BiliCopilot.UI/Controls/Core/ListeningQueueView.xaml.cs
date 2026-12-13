// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using Richasy.BiliKernel.Models.Media;
using System.ComponentModel;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningQueueView : PlayerControlBase
{
    private PlayerViewModel? _player;
    private INotifyPropertyChanged? _connector;
    private VideoPlayerPartSectionDetailViewModel? _parts;
    private bool _refreshing;

    public ListeningQueueView()
    {
        InitializeComponent();
        Loaded += (_, _) => Observe(ViewModel);
        Unloaded += (_, _) =>
        {
            if (!IsLoaded)
            {
                Observe(null);
            }
        };
    }

    protected override void OnViewModelChanged(PlayerViewModel? oldValue, PlayerViewModel? newValue)
    {
        if (IsLoaded)
        {
            Observe(newValue);
        }
    }

    private static string PartNumber(int index) => $"P{index}";

    private void Observe(PlayerViewModel? player)
    {
        _player?.PropertyChanged -= OnPlayerChanged;
        _connector?.PropertyChanged -= OnConnectorChanged;
        _player = player;
        _connector = player?.Connector as INotifyPropertyChanged;
        _player?.PropertyChanged += OnPlayerChanged;
        _connector?.PropertyChanged += OnConnectorChanged;
        RefreshSources();
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PlayerViewModel.Connector))
        {
            Observe(ViewModel);
        }
        else if (args.PropertyName == nameof(PlayerViewModel.IsChapterListAvailable))
        {
            RefreshSources();
        }
    }

    private void OnConnectorChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(VideoConnectorViewModel.Sections))
        {
            RefreshSources();
        }
    }

    private void RefreshSources()
    {
        // Keep a user's choice when chapter data arrives or the player changes parts.
        var previous = (Sources.SelectedItem as ComboBoxItem)?.Tag?.GetType();
        _refreshing = true;
        Sources.Items.Clear();
        if (_connector is VideoConnectorViewModel video)
        {
            var primary = video.ListeningQueue;
            AddSource(primary);
            foreach (var section in video.Sections ?? [])
            {
                if (section != primary && section is VideoPlayerSeasonSectionDetailViewModel or VideoPlayerPlaylistSectionDetailViewModel)
                {
                    AddSource(section);
                }
            }
        }
        else if (_connector is PgcConnectorViewModel pgc)
        {
            AddSource(pgc.ListeningQueue);
        }

        if (_player?.IsChapterListAvailable == true)
        {
            Sources.Items.Add(new ComboBoxItem { Content = _player.ChapterListToolTip, Tag = _player.Chapters });
        }

        Sources.SelectedItem = Sources.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag.GetType() == previous)
            ?? Sources.Items.FirstOrDefault();
        _refreshing = false;
        ShowSelection();
    }

    private void AddSource(IPlayerSectionDetailViewModel? source)
    {
        if (source is not null)
        {
            Sources.Items.Add(new ComboBoxItem { Content = source.Title, Tag = source });
        }
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_refreshing)
        {
            ShowSelection();
        }
    }

    private void ShowSelection()
    {
        var item = Sources.SelectedItem as ComboBoxItem;
        _parts?.PropertyChanged -= OnPartsChanged;
        _parts = item?.Tag as VideoPlayerPartSectionDetailViewModel;
        _parts?.PropertyChanged += OnPartsChanged;
        var multiple = Sources.Items.Count > 1;
        Sources.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        SourceName.Visibility = multiple ? Visibility.Collapsed : Visibility.Visible;
        SourceName.Text = item?.Content as string ?? ResourceToolkit.GetLocalizedString(StringNames.ListeningCurrent);
        SingleTrack.Visibility = item is null ? Visibility.Visible : Visibility.Collapsed;
        ChapterList.Visibility = item is not null && item.Tag == _player?.Chapters ? Visibility.Visible : Visibility.Collapsed;
        Section.Content = _parts is null ? item?.Tag as IPlayerSectionDetailViewModel : null;
        Section.Visibility = Section.Content is null ? Visibility.Collapsed : Visibility.Visible;
        Parts.Visibility = _parts is null ? Visibility.Collapsed : Visibility.Visible;
        Filter.Visibility = _parts?.Parts.Count > 6 ? Visibility.Visible : Visibility.Collapsed;
        if (Filter.Visibility == Visibility.Collapsed && Filter.Text.Length > 0)
        {
            Filter.Text = string.Empty;
        }

        UpdateParts();
    }

    private void OnPartsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(VideoPlayerPartSectionDetailViewModel.SelectedPart) or nameof(VideoPlayerPartSectionDetailViewModel.Parts))
        {
            UpdateParts();
        }
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs args) => UpdateParts();

    private void UpdateParts()
    {
        var query = Filter.Text.Trim();
        var parts = _parts?.Parts;
        if (parts is not null && query.Length > 0)
        {
            parts = parts.Where(p => p.Identifier.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                || PartNumber(p.Index).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        Parts.ItemsSource = parts;
        NoMatches.Visibility = parts?.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_parts?.SelectedPart is { } selected && parts?.Contains(selected) == true)
        {
            Parts.SelectedItem = selected;
            Parts.ScrollIntoView(selected);
        }

        if (_parts is not null && Sources.Items.Count == 1)
        {
            SourceName.Text = $"{_parts.Title}   {_parts.SelectedPart?.Index ?? 0} / {_parts.Parts.Count}";
        }
    }

    private void OnPartClick(object sender, ItemClickEventArgs args)
    {
        if (_parts is { } section && args.ClickedItem is VideoPart part && section.SelectedPart != part)
        {
            section.SelectPartCommand.Execute(part);
        }
    }

    private void OnRestartClick(object sender, RoutedEventArgs args)
        => ViewModel?.SeekToTimestampCommand.Execute(0d);
}
