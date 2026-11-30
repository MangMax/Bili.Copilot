// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls;
using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace BiliCopilot.UI.Pages;

/// <summary>
/// 下载页面.
/// </summary>
public sealed partial class DownloadPage : Page, IInitializePage, ICancelPageViewModel
{
    private readonly SelectorBarItem _completedTab;
    private DownloadTaskViewModel? _detailsTask;
    private readonly ObservableCollection<DownloadedEpisodeCard> _episodeCards = [];
    private string? _episodeKey;
    private DownloadFileRow? _audioRow;
    private MediaPlayer? _audioPlayer;
    private readonly DispatcherTimer _audioTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadPage"/> class.
    /// </summary>
    public DownloadPage()
    {
        ViewModel = this.Get<DownloadPageViewModel>();
        InitializeComponent();
        EpisodeCards.ItemsSource = _episodeCards;
        _audioTimer.Tick += OnAudioTick;
        _completedTab = new SelectorBarItem
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.DownloadCompleted),
            Tag = true,
        };
        var pending = new SelectorBarItem
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.DownloadPendingTab),
            Tag = false,
        };
        Tabs.SetItems(new[] { _completedTab, pending }, ViewModel.ShowCompleted ? _completedTab.Tag : pending.Tag);
        Tabs.SelectionChanged += OnTabChanged;
        // CLR 数组在 NativeAOT 下无法封送到 WinRT ItemsSource（E_INVALIDARG），必须用 ObservableCollection。
        DetailsCategories.ItemsSource = new ObservableCollection<DownloadFileCategory>
        {
            CreateCategory(DownloadOutputKind.Video, StringNames.Video, "IconFilmstripPlay"),
            CreateCategory(DownloadOutputKind.Audio, StringNames.Audio, "IconSpeaker2"),
            CreateCategory(DownloadOutputKind.Danmaku, StringNames.Danmaku, "IconDanmaku"),
            CreateCategory(DownloadOutputKind.Cover, StringNames.DownloadCoverTag, "IconSaveImage"),
        };
        DetailsCategories.SelectionChanged += OnDownloadCategoryChanged;
        Loaded += OnLoaded;
        Unloaded += (_, _) => StopAudioPreview();
    }

    public DownloadPageViewModel ViewModel { get; }

    /// <inheritdoc/>
    public void Initialize()
    {
        ShowDownloads();
        ViewModel.ShowCompleted = true;
        ViewModel.IsSelecting = false;
        Tabs.Select(_completedTab.Tag);
        DownloadScrollView.ScrollTo(0, 0);
    }

    /// <inheritdoc/>
    public void CancelLoading() => StopAudioPreview();

    private static DownloadFileCategory CreateCategory(DownloadOutputKind kind, StringNames name, string icon)
        => new(kind, ResourceToolkit.GetLocalizedString(name), (string)Application.Current.Resources[icon]);

    private void OnTabChanged(object? sender, EventArgs e)
    {
        ViewModel.ShowCompleted = Tabs.SelectedItem is true;
        DownloadScrollView.ScrollTo(0, 0);
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        await ViewModel.InspectDownloadMediaAsync();
        await ViewModel.LoadDownloadMetadataAsync();
        if (DownloadEpisodes.Visibility == Visibility.Visible && _detailsTask is { } task)
            UpdateEpisodeCards(task);
        if (DetailsCategories.SelectedItem is DownloadFileCategory { Kind: DownloadOutputKind.Video })
            UpdateDetailsFiles();
    }

    private async void OnDownloadCardClick(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: DownloadTaskViewModel task })
        {
            return;
        }

        if (!task.IsSelectionVisible && task.IsComplete && task.IsCollection)
        {
            await ShowEpisodesAsync(task);
            return;
        }

        if (task.IsSelectionVisible || task.IsComplete || task.Parts.Count == 0)
        {
            await task.PlayCommand.ExecuteAsync(null);
            return;
        }

        ProgressTitle.Text = task.Title;
        ProgressParts.ItemsSource = task.Parts;
        DownloadList.Visibility = Visibility.Collapsed;
        DownloadProgressDetails.Visibility = Visibility.Visible;
    }

    private async void OnManageDownload(object sender, RoutedEventArgs args)
    {
        if (sender is not MenuFlyoutItem { Tag: DownloadTaskViewModel task })
        {
            return;
        }

        if (task.IsCollection)
            await ShowEpisodesAsync(task);
        else
            await ShowFilesAsync(task);
    }

    private async Task ShowEpisodesAsync(DownloadTaskViewModel task)
    {
        StopAudioPreview();
        if (!ReferenceEquals(_detailsTask, task))
            _episodeCards.Clear();
        _detailsTask = task;
        _episodeKey = null;
        DetailsFilesHost.Content = null;
        DetailsFolder.Command = null;
        EpisodesTitle.Text = task.Title;
        EpisodeProgress.Content = task;
        DownloadList.Visibility = DownloadDetails.Visibility = Visibility.Collapsed;
        DownloadEpisodes.Visibility = Visibility.Visible;
        await task.InspectMediaAsync();
        if (ReferenceEquals(_detailsTask, task) && DownloadEpisodes.Visibility == Visibility.Visible)
            UpdateEpisodeCards(task);
    }

    private void UpdateEpisodeCards(DownloadTaskViewModel task)
    {
        var episodes = task.GetEpisodes();
        var keys = episodes.Select(episode => episode.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = _episodeCards.Count - 1; index >= 0; index--)
        {
            if (!keys.Contains(_episodeCards[index].Episode.Key))
                _episodeCards.RemoveAt(index);
        }

        for (var index = 0; index < episodes.Count; index++)
        {
            var episode = episodes[index];
            var card = _episodeCards.FirstOrDefault(item => string.Equals(item.Episode.Key, episode.Key, StringComparison.OrdinalIgnoreCase));
            if (card is null)
            {
                _episodeCards.Insert(index, new DownloadedEpisodeCard(episode));
            }
            else
            {
                var previousIndex = _episodeCards.IndexOf(card);
                if (previousIndex != index)
                    _episodeCards.Move(previousIndex, index);

                if (!card.Episode.HasSameCard(episode) || !card.Episode.Paths.SequenceEqual(episode.Paths, StringComparer.OrdinalIgnoreCase))
                    card.Episode = episode;
            }
        }
    }

    private async void OnEpisodeCardClick(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is { } task && sender is FrameworkElement { Tag: DownloadedEpisodeCard card })
            await task.PlayOutputsAsync(card.Episode.Paths);
    }

    private async void OnManageEpisode(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is { } task && sender is FrameworkElement { Tag: DownloadedEpisodeCard card })
            await ShowFilesAsync(task, card.Episode);
    }

    private async void OnOpenEpisodeFolder(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: DownloadedEpisodeCard card } && Path.GetDirectoryName(card.Episode.Path) is { } folder)
            await Windows.System.Launcher.LaunchFolderPathAsync(folder);
    }

    private void OnRemoveEpisodeRecord(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { IsUpdatingDanmaku: false } task
            || sender is not FrameworkElement { Tag: DownloadedEpisodeCard card })
            return;

        ViewModel.RemoveEpisodeRecord(task, card.Episode);
        UpdateAfterEpisodeRemoval(task);
    }

    private async void OnDeleteEpisodeFiles(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { IsUpdatingDanmaku: false } task
            || sender is not FrameworkElement { Tag: DownloadedEpisodeCard card })
            return;

        var episode = card.Episode;
        var message = string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteCardFilesConfirm), episode.Title);
        if (!await ConfirmDeleteDownloadFilesAsync(message) || !ReferenceEquals(_detailsTask, task) || task.IsUpdatingDanmaku)
            return;

        var failed = ViewModel.DeleteEpisodeFiles(task, episode);
        ShowDeleteResult(failed);
        UpdateAfterEpisodeRemoval(task);
    }

    private void UpdateAfterEpisodeRemoval(DownloadTaskViewModel task)
    {
        if (task.HasOutputs)
            UpdateEpisodeCards(task);
        else
            ShowDownloads();
    }

    private async void OnPlayEpisodeOnline(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: DownloadPlaybackFile file })
            await file.PlayOnlineAsync();
    }

    private async void OnFetchEpisodeDanmaku(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { IsUpdatingDanmaku: false } task
            || sender is not MenuFlyoutItem { Tag: DownloadPlaybackFile file })
            return;

        await task.RefreshDanmakuAsync([file]);
        if (ReferenceEquals(_detailsTask, task) && DownloadEpisodes.Visibility == Visibility.Visible)
            UpdateEpisodeCards(task);
    }

    private async void OnBackToEpisodes(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is { } task)
            await ShowEpisodesAsync(task);
    }

    private async Task ShowFilesAsync(DownloadTaskViewModel task, DownloadedEpisode? episode = null)
    {
        DetailsFilesHost.Content = null;
        _detailsTask = task;
        _episodeKey = episode?.Key;
        DetailsEpisodeBreadcrumb.Visibility = episode is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsTitle.Text = episode?.Title ?? task.Title;
        DetailsFolder.Command = task.OpenFolderCommand;
        DownloadList.Visibility = Visibility.Collapsed;
        DownloadEpisodes.Visibility = Visibility.Collapsed;
        DownloadDetails.Visibility = Visibility.Visible;
        await task.InspectMediaAsync();
        if (!ReferenceEquals(_detailsTask, task) || _episodeKey != episode?.Key || DownloadDetails.Visibility != Visibility.Visible)
            return;

        if (DetailsCategories.SelectedItem is DownloadFileCategory { Kind: DownloadOutputKind.Video })
        {
            UpdateDetailsFiles();
        }
        else
        {
            DetailsCategories.Select((int)DownloadOutputKind.Video);
        }
    }

    private void OnBackToDownloads(object sender, RoutedEventArgs args) => ShowDownloads();

    private void ShowDownloads()
    {
        StopAudioPreview();
        _detailsTask = null;
        _episodeKey = null;
        EpisodeProgress.Content = null;
        DownloadEpisodes.Visibility = Visibility.Collapsed;
        DetailsFilesHost.Content = null;
        DetailsFolder.Command = null;
        DownloadDetails.Visibility = Visibility.Collapsed;
        DownloadProgressDetails.Visibility = Visibility.Collapsed;
        ProgressParts.ItemsSource = null;
        DownloadList.Visibility = Visibility.Visible;
    }

    private void OnDownloadCategoryChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        StopAudioPreview();
        UpdateDetailsFiles();
        PageTransition.SetTrigger(DetailsContent, sender.SelectedItem);
    }

    private void UpdateDetailsFiles()
    {
        if (_detailsTask is not { } task || DetailsCategories.SelectedItem is not DownloadFileCategory category)
        {
            return;
        }

        var kind = category.Kind;
        // CLR 数组在 NativeAOT 下无法封送到 WinRT ItemsSource（E_INVALIDARG），必须用 ObservableCollection。
        var files = new ObservableCollection<DownloadFileRow>(GetScopedOutputs(task, kind).Select(path => CreateFileRow(task, path, kind)));
        var useCards = kind is DownloadOutputKind.Video or DownloadOutputKind.Cover;
        var template = (DataTemplate)Resources[kind switch
        {
            DownloadOutputKind.Video => "DownloadVideoFileCardTemplate",
            DownloadOutputKind.Audio => "DownloadAudioRowTemplate",
            DownloadOutputKind.Danmaku => "DownloadFileRowTemplate",
            _ => "DownloadFileCardTemplate",
        }];
        DetailsFilesHost.Content = new ItemsControl
        {
            ItemsPanel = (ItemsPanelTemplate)Resources[useCards ? "DownloadFileGridPanel" : "DownloadFileStackPanel"],
            ItemTemplate = template,
            ItemsSource = files,
        };
        DetailsEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailsDanmakuActions.Visibility = kind == DownloadOutputKind.Danmaku && GetScopedOutputs(task, DownloadOutputKind.Video).Any()
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private IEnumerable<string> GetScopedOutputs(DownloadTaskViewModel task, DownloadOutputKind kind)
    {
        var outputs = task.GetOutputs(kind);
        if (_episodeKey is null)
            return outputs;

        var episode = task.GetEpisodes().FirstOrDefault(item => item.Key == _episodeKey);
        return episode is null ? [] : outputs.Intersect(episode.Paths, StringComparer.OrdinalIgnoreCase);
    }

    private static DownloadFileRow CreateFileRow(DownloadTaskViewModel task, string path, DownloadOutputKind kind)
    {
        var media = task.Files.FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase));
        var exists = File.Exists(path);
        var name = Path.GetFileName(path);
        var label = !exists ? ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing) : kind switch
        {
            DownloadOutputKind.Video => media?.Quality,
            DownloadOutputKind.Danmaku => ReadDanmakuSummary(path),
            _ => null,
        };
        var cover = !exists ? null : kind switch
        {
            DownloadOutputKind.Cover => new Uri(path),
            DownloadOutputKind.Video => task.GetFileCover(path, includeVideoMetadata: true),
            _ => null,
        };
        var open = ResourceToolkit.GetLocalizedString(kind == DownloadOutputKind.Audio ? StringNames.DownloadPreviewAudio : StringNames.DownloadOpenFile);
        return new DownloadFileRow(task, path, name, kind, cover, label, open);
    }

    private static string ReadDanmakuSummary(string path)
    {
        try
        {
            var count = DownloadedDanmaku.Load(path, path).Count;
            return string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDanmakuSummary), count, File.GetLastWriteTime(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or OverflowException)
        {
            return ResourceToolkit.GetLocalizedString(StringNames.Error);
        }
    }

    private async void OnOpenDownloadFile(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { } task || sender is not FrameworkElement { Tag: DownloadFileRow file })
        {
            return;
        }

        try
        {
            if (!File.Exists(file.Path))
            {
                ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing));
                UpdateDetailsFiles();
                return;
            }

            if (file.Kind == DownloadOutputKind.Audio)
            {
                await ToggleAudioPreviewAsync(task, file);
            }
            else
            {
                await task.OpenOutputAsync(file.Path, file.Kind);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFileError(ex.Message);
        }
    }

    private async Task ToggleAudioPreviewAsync(DownloadTaskViewModel task, DownloadFileRow file)
    {
        if (ReferenceEquals(_audioRow, file) && _audioPlayer is { } current)
        {
            file.IsPlaying = !file.IsPlaying;
            if (file.IsPlaying)
            {
                current.Play();
                _audioTimer.Start();
            }
            else
            {
                current.Pause();
                _audioTimer.Stop();
            }

            return;
        }

        var storageFile = await StorageFile.GetFileFromPathAsync(file.Path);
        if (Visibility != Visibility.Visible || !ReferenceEquals(_detailsTask, task)
            || DetailsCategories.SelectedItem is not DownloadFileCategory { Kind: DownloadOutputKind.Audio })
        {
            return;
        }

        StopAudioPreview();
        var player = new MediaPlayer { Source = MediaSource.CreateFromStorageFile(storageFile) };
        _audioPlayer = player;
        _audioRow = file;
        player.MediaEnded += OnAudioFinished;
        player.MediaFailed += (sender, args) => OnAudioFinished(sender, args);
        file.ShowAudioProgress = true;
        file.IsPlaying = true;
        player.Play();
        _audioTimer.Start();
    }

    private void OnAudioFinished(MediaPlayer sender, object args)
        => DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _audioPlayer))
            {
                StopAudioPreview();
            }
        });

    private void OnAudioTick(object? sender, object args)
    {
        if (_audioPlayer is { PlaybackSession: { } session } && _audioRow is { } row && session.NaturalDuration > TimeSpan.Zero)
        {
            row.AudioProgress = Math.Clamp(100 * session.Position.TotalSeconds / session.NaturalDuration.TotalSeconds, 0, 100);
        }
    }

    private void StopAudioPreview()
    {
        _audioTimer.Stop();
        var player = _audioPlayer;
        _audioPlayer = null;
        player?.Dispose();
        if (_audioRow is { } row)
        {
            row.IsPlaying = false;
            row.ShowAudioProgress = false;
            row.AudioProgress = 0;
            _audioRow = null;
        }
    }

    private async void OnDeleteCardDownloadFiles(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: DownloadTaskViewModel { CanRemove: true, IsUpdatingDanmaku: false } task })
        {
            var message = string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteCardFilesConfirm), task.Title);
            await ConfirmDeleteDownloadFilesAsync([task], message);
        }
    }

    private async void OnDeleteSelectedDownloadFiles(object sender, RoutedEventArgs args)
    {
        var tasks = ViewModel.GetSelectedDownloads();
        if (tasks.Length > 0)
        {
            var message = string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteSelectedFilesConfirm), tasks.Length);
            await ConfirmDeleteDownloadFilesAsync(tasks, message);
        }
    }

    private async Task ConfirmDeleteDownloadFilesAsync(DownloadTaskViewModel[] tasks, string message)
    {
        if (await ConfirmDeleteDownloadFilesAsync(message))
            ShowDeleteResult(ViewModel.DeleteDownloadFiles(tasks));
    }

    private async Task<bool> ConfirmDeleteDownloadFilesAsync(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteFiles),
            Content = message,
            PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.Delete),
            CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void ShowDeleteResult(int failed)
    {
        if (failed > 0)
        {
            ShowFileError(string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteFilesFailed), failed));
        }
    }

    private async void OnDeleteDownloadFile(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { } task || sender is not FrameworkElement { Tag: DownloadFileRow file }
            || task.IsUpdatingDanmaku || file.IsPlaying)
        {
            return;
        }

        var path = file.Path;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = ResourceToolkit.GetLocalizedString(StringNames.Delete),
            Content = string.Format(ResourceToolkit.GetLocalizedString(file.Kind == DownloadOutputKind.Danmaku
                ? StringNames.DownloadDeleteDanmakuConfirm : StringNames.DownloadDeleteFileConfirm), Path.GetFileName(path)),
            PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.Delete),
            CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            StopAudioPreview();
            ViewModel.DeleteOutput(task, path);
            if (task.HasOutputs)
            {
                if (_episodeKey is not null && !task.GetEpisodes().Any(item => item.Key == _episodeKey))
                    await ShowEpisodesAsync(task);
                else
                    UpdateDetailsFiles();
            }
            else
            {
                ShowDownloads();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFileError(ex.Message);
        }
    }

    private async void OnRefreshDetailsDanmaku(object sender, RoutedEventArgs args)
    {
        if (_detailsTask is not { } task)
        {
            return;
        }

        DetailsProgress.IsActive = true;
        RefreshDetailsDanmaku.IsEnabled = false;
        try
        {
            var files = GetScopedOutputs(task, DownloadOutputKind.Video).ToHashSet(StringComparer.OrdinalIgnoreCase);
            await task.RefreshDanmakuAsync(task.Files.Where(file => files.Contains(file.Path)).ToArray());
        }
        finally
        {
            DetailsProgress.IsActive = false;
            RefreshDetailsDanmaku.IsEnabled = true;
            UpdateDetailsFiles();
        }
    }

    private void ShowFileError(string message)
        => this.Get<AppViewModel>().ShowTipCommand.Execute((message, Richasy.WinUIKernel.Share.Base.InfoType.Error));
}

internal sealed record DownloadFileCategory(DownloadOutputKind Kind, string Title, string Glyph);

internal sealed partial class DownloadFileRow(DownloadTaskViewModel task, string path, string name, DownloadOutputKind kind, Uri? cover, string? label, string openLabel) : ObservableObject
{
    public DownloadTaskViewModel Task { get; } = task;
    public string Path { get; } = path;
    public string Name { get; } = name;
    public string Title => Task.GetMediaTitle(Path);
    public DownloadOutputKind Kind { get; } = kind;
    public Uri? Cover { get; } = cover;
    public string? Label { get; } = label;
    public string OpenLabel { get; } = openLabel;
    public IReadOnlyList<string> VideoTypeLabels { get; } = new[] { ResourceToolkit.GetLocalizedString(StringNames.Video) };

    public bool HasLabel => Label is not null;

    public bool IsMissing { get; } = !File.Exists(path);

    public string? QualityLabel => IsMissing ? null : Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioAction), nameof(AudioGlyph), nameof(CanDelete))]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial bool ShowAudioProgress { get; set; }

    [ObservableProperty]
    public partial double AudioProgress { get; set; }

    public string AudioAction => IsPlaying ? ResourceToolkit.GetLocalizedString(StringNames.Pause) : OpenLabel;
    public string AudioGlyph => IsPlaying ? BiliCopilot.UI.Icons.IconGlyph.PauseFilled : BiliCopilot.UI.Icons.IconGlyph.PlayFilled;
    public bool CanDelete => !IsPlaying;
}
