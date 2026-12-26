// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls;
using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace BiliCopilot.UI.Pages;

/// <summary>
/// 下载页面.
/// </summary>
public sealed partial class DownloadPage : Page, IInitializePage, ICancelPageViewModel
{
    private void OnTaskRowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var row = (Grid)sender;
        var compact = e.NewSize.Width < 560;
        var actions = (StackPanel)row.FindName("TaskActions");
        if (Grid.GetColumn(actions) == (compact ? 1 : 3))
            return;

        var cover = (Border)row.FindName("TaskCover");
        var details = (Grid)row.FindName("TaskDetails");
        Grid.SetColumnSpan(details, compact ? 2 : 1);
        Grid.SetColumn(actions, compact ? 1 : 3);
        actions.HorizontalAlignment = HorizontalAlignment.Center;
        actions.VerticalAlignment = compact ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        cover.Margin = compact ? new Thickness(0, 0, 0, 36) : default;
    }

    private readonly SelectorBarItem _completedTab;
    private readonly SelectorBarItem _pendingTab;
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
        ApplyTaskListLayout();
        EpisodeCards.ItemsSource = _episodeCards;
        _audioTimer.Tick += OnAudioTick;
        _completedTab = new SelectorBarItem
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.DownloadCompleted),
            Tag = true,
        };
        _pendingTab = new SelectorBarItem
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.DownloadPendingTab),
            Tag = false,
        };
        Tabs.SetItems(new[] { _completedTab, _pendingTab }, ViewModel.ShowCompleted ? _completedTab.Tag : _pendingTab.Tag);
        Tabs.SelectionChanged += OnTabChanged;
        // CLR 数组在 NativeAOT 下无法封送到 WinRT ItemsSource（E_INVALIDARG），必须用 ObservableCollection。
        DetailsCategories.ItemsSource = new ObservableCollection<DownloadFileCategory>
        {
            CreateCategory(DownloadOutputKind.Video, StringNames.Video, "IconFilmstripPlay"),
            CreateCategory(DownloadOutputKind.Audio, StringNames.Audio, "IconSpeaker2"),
            CreateCategory(DownloadOutputKind.Danmaku, StringNames.Danmaku, "IconDanmaku"),
            CreateCategory(DownloadOutputKind.Subtitle, StringNames.Subtitle, "IconSubtitles"),
            CreateCategory(DownloadOutputKind.Cover, StringNames.DownloadCoverTag, "IconSaveImage"),
        };
        DetailsCategories.SelectionChanged += OnDownloadCategoryChanged;
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= OnDownloadCountChanged;
            StopAudioPreview();
        };
    }

    public DownloadPageViewModel ViewModel { get; }

    public static string SafeReason(string reason)
        => PrivateLocationPattern().Replace(BBDownT.Core.Logger.RedactSensitiveText(reason), "…");

    [GeneratedRegex(@"https?://[^\s，。；]+|(?:[a-z]:[\\/]|\\\\)[^'""，。；\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex PrivateLocationPattern();

    private void FocusSection(FrameworkElement section)
        => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (IsLoaded && section.Visibility == Visibility.Visible
                && Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(section) is UIElement target)
                target.Focus(FocusState.Keyboard);
        });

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
        ApplyTaskListLayout();
        DownloadScrollView.ScrollTo(0, 0);
    }

    private void UpdateTabCounts()
    {
        _completedTab.Text = FormatTabLabel(ResourceToolkit.GetLocalizedString(StringNames.DownloadCompleted), ViewModel.CompletedCount);
        _pendingTab.Text = FormatTabLabel(ResourceToolkit.GetLocalizedString(StringNames.DownloadPendingTab), ViewModel.PendingCount);
    }

    private static string FormatTabLabel(string label, int count)
        => count > 0 ? $"{label} {count}" : label;

    private void ApplyTaskListLayout()
    {
        TaskRepeater.Layout = ViewModel.ShowCompleted
            ? new Controls.Moment.MomentStaggeredLayout { MinItemWidth = 232, ColumnSpacing = 20, RowSpacing = 20 }
            : new StackLayout { Spacing = 4 };
    }

    private void OnDownloadCountChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DownloadPageViewModel.CompletedCount) or nameof(DownloadPageViewModel.PendingCount))
            UpdateTabCounts();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        ViewModel.PropertyChanged += OnDownloadCountChanged;
        UpdateTabCounts();
        await Task.WhenAll(ViewModel.InspectDownloadMediaAsync(), ViewModel.RestoreQueueAsync());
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

        if (!task.IsComplete && task.Parts.Count == 0)
        {
            return;
        }

        if (task.IsSelectionVisible || task.IsComplete)
        {
            await task.PlayCommand.ExecuteAsync(null);
            return;
        }

        ProgressTitle.Text = task.Title;
        foreach (var part in task.Parts)
            part.RefreshLocalVideo();
        ProgressParts.ItemsSource = task.Parts;
        DownloadList.Visibility = Visibility.Collapsed;
        DownloadProgressDetails.Visibility = Visibility.Visible;
        FocusSection(DownloadProgressDetails);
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
        FocusSection(DownloadEpisodes);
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
        StopAudioPreview();
        DetailsFilesHost.Content = null;
        _detailsTask = task;
        _episodeKey = episode?.Key;
        DetailsEpisodeBreadcrumb.Visibility = episode is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsTitle.Text = episode?.Title ?? task.Title;
        DetailsFolder.Command = episode is null
            ? task.OpenFolderCommand
            : new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => task.OpenOutputFolderAsync(episode.Paths));
        DownloadList.Visibility = Visibility.Collapsed;
        DownloadEpisodes.Visibility = Visibility.Collapsed;
        DownloadDetails.Visibility = Visibility.Visible;
        FocusSection(DownloadDetails);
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
        if (DownloadList.Visibility == Visibility.Collapsed)
            FocusSection(DownloadList);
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
        if (DetailsCategories.ItemsSource is ObservableCollection<DownloadFileCategory> categories)
        {
            foreach (var item in categories)
            {
                item.Count = GetScopedOutputs(task, item.Kind).Count();
            }
        }

        var useCards = kind is DownloadOutputKind.Video or DownloadOutputKind.Cover;
        var template = (DataTemplate)Resources[kind switch
        {
            DownloadOutputKind.Video => "DownloadVideoFileCardTemplate",
            DownloadOutputKind.Audio => "DownloadAudioRowTemplate",
            DownloadOutputKind.Cover => "DownloadFileCardTemplate",
            // 字幕与弹幕都是无封面的文本文件，用行式布局（媒体卡片会留下大片空白占位）.
            _ => "DownloadFileRowTemplate",
        }];
        DetailsFilesHost.Content = new ItemsControl
        {
            ItemsPanel = (ItemsPanelTemplate)Resources[useCards ? "DownloadFileGridPanel" : "DownloadFileStackPanel"],
            ItemTemplate = template,
            ItemsSource = files,
        };
        DetailsEmpty.Visibility = files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (files.Count == 0)
        {
            // 空态三件套：图标延续分类轨道的视觉语言，引导语给出下一步去哪操作，
            // 与「正在下载」页的空态（图标+文案+引导）保持同一套体系.
            DetailsEmptyIcon.Glyph = category.Glyph;
            DetailsEmptyHint.Text = ResourceToolkit.GetLocalizedString(kind switch
            {
                DownloadOutputKind.Video => StringNames.DownloadCategoryEmptyVideoHint,
                DownloadOutputKind.Audio => StringNames.DownloadCategoryEmptyAudioHint,
                DownloadOutputKind.Danmaku => StringNames.DownloadCategoryEmptyDanmakuHint,
                DownloadOutputKind.Subtitle => StringNames.DownloadCategoryEmptySubtitleHint,
                _ => StringNames.DownloadCategoryEmptyCoverHint,
            });
        }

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
        var info = new FileInfo(path);
        var exists = info.Exists;
        var name = Path.GetFileName(path);
        var label = !exists ? ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing) : kind switch
        {
            DownloadOutputKind.Video => media?.Quality,
            DownloadOutputKind.Danmaku when !task.CanDeleteOutput(path) => ResourceToolkit.GetLocalizedString(StringNames.DownloadDanmakuReadOnly),
            DownloadOutputKind.Danmaku => ReadDanmakuSummary(path),
            DownloadOutputKind.Subtitle => ReadSubtitleSummary(path),
            _ => null,
        };

        // 文件管理的核心问题是「这是什么文件」：体积与写入时间是最基本的两项元数据，
        // 无论文件类型都必须出现；清晰度/条目数等业务信息排在前面.
        if (exists)
        {
            // 弹幕/字幕的摘要里已含获取时间，只补体积；其余类型体积与日期一起补上.
            // 精确到分钟的时间戳对文件管理没有任何决策价值，反而把黑条撑得毛糙，只留日期.
            var metadata = kind is DownloadOutputKind.Danmaku or DownloadOutputKind.Subtitle
                ? info.Length.FormatByteSize()
                : $"{info.Length.FormatByteSize()} · {info.LastWriteTime:d}";
            label = string.IsNullOrEmpty(label) ? metadata : $"{label} · {metadata}";
        }

        var cover = !exists ? null : kind switch
        {
            DownloadOutputKind.Cover => new Uri(path),
            DownloadOutputKind.Video => task.GetFileCover(path, includeVideoMetadata: true),
            _ => null,
        };
        var open = ResourceToolkit.GetLocalizedString(kind switch
        {
            DownloadOutputKind.Audio => StringNames.DownloadPreviewAudio,
            DownloadOutputKind.Subtitle => StringNames.DownloadPreviewSubtitle,
            _ => StringNames.DownloadOpenFile,
        });
        return new DownloadFileRow(task, path, name, kind, cover, label, open, !exists);
    }

    private static string ReadSubtitleSummary(string path)
    {
        try
        {
            var entries = SubtitlePreviewText.Parse(File.ReadAllText(path));
            return entries.Length > 0
                ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadDanmakuSummary), entries.Length, File.GetLastWriteTime(path))
                : ResourceToolkit.GetLocalizedString(StringNames.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            return ResourceToolkit.GetLocalizedString(StringNames.Error);
        }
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
                StopAudioPreview();
                ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing));
                UpdateDetailsFiles();
                return;
            }

            if (file.Kind == DownloadOutputKind.Audio)
            {
                await ToggleAudioPreviewAsync(task, file);
            }
            else if (file.Kind == DownloadOutputKind.Cover)
            {
                OpenCoverGallery(task, file);
            }
            else if (file.Kind == DownloadOutputKind.Subtitle)
            {
                await PreviewSubtitleAsync(file);
            }
            else
            {
                await task.OpenOutputAsync(file.Path, file.Kind);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileAccessFailed));
        }
    }

    private void OpenCoverGallery(DownloadTaskViewModel task, DownloadFileRow file)
    {
        var images = GetScopedOutputs(task, DownloadOutputKind.Cover)
            .Where(File.Exists)
            .Select(path => new Richasy.BiliKernel.Models.Appearance.BiliImage(new Uri(path)))
            .ToList();
        var selected = images.FirstOrDefault(image => string.Equals(image.Uri.LocalPath, file.Path, StringComparison.OrdinalIgnoreCase)) ?? new(new Uri(file.Path));
        new Forms.GalleryWindow(selected, images).Activate();
    }

    private async Task PreviewSubtitleAsync(DownloadFileRow file)
    {
        string text;
        SubtitlePreviewText.Entry[] entries;
        try
        {
            entries = SubtitlePreviewText.Parse(await File.ReadAllTextAsync(file.Path));
            if (entries.Length == 0)
            {
                ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.Error));
                return;
            }

            text = SubtitlePreviewText.Render(entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileAccessFailed));
            return;
        }

        // 双列分层布局：时间码降灰等宽占左列，台词主色可换行占右列，
        // 长字幕文件（数百条）也能逐条扫读，而不是一坨同色等宽文本.
        const int maxPreviewEntries = 400;
        var previewEntries = entries.Take(maxPreviewEntries)
            .Select(entry => new SubtitlePreviewEntry(FormatPreviewTime(entry.Start), entry.Text))
            .ToList();
        if (entries.Length > maxPreviewEntries)
        {
            previewEntries.Add(new SubtitlePreviewEntry(string.Empty, $"... 共 {entries.Length} 条，仅预览前 {maxPreviewEntries} 条"));
        }

        var viewer = new ScrollViewer
        {
            MaxHeight = 480,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new ItemsControl
            {
                ItemsSource = previewEntries,
                ItemTemplate = (DataTemplate)Resources["SubtitlePreviewEntryTemplate"],
            },
        };
        var caption = new TextBlock
        {
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorTertiaryBrush"],
            Style = (Microsoft.UI.Xaml.Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Text = file.Name,
            TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            // 标题展示「在预览什么」，原始文件名降级为次级说明，而不是让技术文件名当主角.
            Title = $"{ResourceToolkit.GetLocalizedString(StringNames.DownloadPreviewSubtitle)} · {file.Title}",
            Content = new StackPanel { Children = { caption, viewer } },
            PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.Copy),
            CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Close),
            // 应用统一的对话框样式（遮罩、圆角、按钮区），否则程序化创建的对话框
            // 没有烟雾层与主题留白，层级感弱得像贴在页面上.
            Style = (Microsoft.UI.Xaml.Style)Application.Current.Resources["DefaultContentDialogStyle"],
            // 复制是唯一有信息价值的动作，给它主题色主按钮权重；关闭退为次要.
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
    }

    private static string FormatPreviewTime(TimeSpan start)
        // 时间码固定位数才能等宽对齐：0:00:02 与 0:12:34 混排时冒号漂移，
        // 补零成 hh:mm:ss 后逐条扫读不再需要对齐成本.
        => start.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture);

    private async Task ToggleAudioPreviewAsync(DownloadTaskViewModel task, DownloadFileRow file)
    {
        var player = _audioPlayer;
        try
        {
            if (!ReferenceEquals(_audioRow, file) || player is null)
            {
                StopAudioPreview();
                player = null;
                player = _audioPlayer = new MediaPlayer();
                var storageFile = await StorageFile.GetFileFromPathAsync(file.Path);
                if (!ReferenceEquals(player, _audioPlayer))
                    return;

                if (!IsLoaded || Visibility != Visibility.Visible || !ReferenceEquals(_detailsTask, task)
                    || DownloadDetails.Visibility != Visibility.Visible
                    || DetailsCategories.SelectedItem is not DownloadFileCategory { Kind: DownloadOutputKind.Audio })
                {
                    StopAudioPreview();
                    return;
                }

                _audioRow = file;
                var queue = DispatcherQueue;
                player.MediaEnded += (sender, _) => queue.TryEnqueue(() =>
                {
                    if (ReferenceEquals(sender, _audioPlayer))
                        StopAudioPreview();
                });
                player.MediaFailed += (sender, _) => queue.TryEnqueue(() => HandleAudioFailure(sender, file));
                player.Source = MediaSource.CreateFromStorageFile(storageFile);
                file.ShowAudioProgress = true;
            }
            else if (file.IsPlaying)
            {
                player.Pause();
                _audioTimer.Stop();
                file.IsPlaying = false;
                return;
            }

            player.Play();
            file.IsPlaying = true;
            _audioTimer.Start();
        }
        catch (Exception)
        {
            HandleAudioFailure(player, file);
        }
    }

    private void HandleAudioFailure(MediaPlayer? player, DownloadFileRow file)
    {
        if (!ReferenceEquals(player, _audioPlayer))
            return;

        StopAudioPreview();
        var missing = !File.Exists(file.Path);
        ShowFileError(ResourceToolkit.GetLocalizedString(missing ? StringNames.DownloadFileMissing : StringNames.DownloadAudioFailed));
        if (missing)
            UpdateDetailsFiles();
    }

    private void OnAudioTick(object? sender, object args)
    {
        if (_audioPlayer is { PlaybackSession: { } session } && _audioRow is { } row && session.NaturalDuration > TimeSpan.Zero)
        {
            row.AudioProgress = Math.Clamp(100 * session.Position.TotalSeconds / session.NaturalDuration.TotalSeconds, 0, 100);
            row.AudioPositionText = DurationFormatter.Format(session.Position);
            row.AudioDurationText = DurationFormatter.Format(session.NaturalDuration);
        }
    }

    private void OnAudioSliderValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
    {
        // 忽略定时器的绑定回写，保留方向键的小步调整。
        if (sender is not Slider { Tag: DownloadFileRow row }
            || _audioPlayer is not { PlaybackSession: { } session }
            || !ReferenceEquals(row, _audioRow)
            || session.NaturalDuration <= TimeSpan.Zero)
        {
            return;
        }

        if (Math.Abs(args.NewValue - row.AudioProgress) < 0.001)
        {
            return;
        }

        session.Position = TimeSpan.FromTicks((long)(session.NaturalDuration.Ticks * args.NewValue / 100));
        row.AudioProgress = args.NewValue;
        row.AudioPositionText = DurationFormatter.Format(session.Position);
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
            row.AudioPositionText = string.Empty;
            row.AudioDurationText = string.Empty;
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
            || task.IsUpdatingDanmaku || !file.CanDelete)
        {
            return;
        }

        var path = file.Path;
        var message = string.Format(ResourceToolkit.GetLocalizedString(file.Kind == DownloadOutputKind.Danmaku
            ? StringNames.DownloadDeleteDanmakuConfirm : StringNames.DownloadDeleteFileConfirm), file.Name);
        if (!await ConfirmDeleteDownloadFilesAsync(message) || !ReferenceEquals(_detailsTask, task) || task.IsUpdatingDanmaku)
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
            ShowFileError(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileAccessFailed));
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

internal sealed partial class DownloadFileCategory(DownloadOutputKind kind, string title, string glyph) : ObservableObject
{
    public DownloadOutputKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string Glyph { get; } = glyph;

    /// <summary>
    /// 该分类下的文件数；切换下载任务时刷新，让用户不用逐个点开才知道里面是空的还是满的.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountLabel), nameof(HasCount))]
    public partial int Count { get; set; }

    public string CountLabel => Count.ToString();

    public bool HasCount => Count > 0;
}

internal sealed partial class DownloadFileRow(DownloadTaskViewModel task, string path, string name, DownloadOutputKind kind, Uri? cover, string? label, string openLabel, bool isMissing) : ObservableObject
{
    public DownloadTaskViewModel Task { get; } = task;
    public string Path { get; } = path;
    public string Name { get; } = name;
    public string Title => Task.GetMediaTitle(Path);

    public string? PartLabel => DownloadFileName.PartLabel(Path);

    public DownloadOutputKind Kind { get; } = kind;
    public Uri? Cover { get; } = cover;
    public string? Label { get; } = label;
    public string OpenLabel { get; } = openLabel;
    public IReadOnlyList<string> VideoTypeLabels { get; } = new[] { ResourceToolkit.GetLocalizedString(StringNames.Video) };

    public string KindGlyph { get; } = (string)Application.Current.Resources[kind == DownloadOutputKind.Danmaku ? "IconDanmaku" : "IconSubtitles"];

    public string OpenGlyph { get; } = (string)Application.Current.Resources[kind == DownloadOutputKind.Subtitle ? "IconEye" : "IconFolderOpen"];

    public bool HasLabel => Label is not null;

    public bool IsMissing { get; } = isMissing;
    public bool CanPreview => !IsMissing;

    public string? QualityLabel => IsMissing ? null : Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AudioAction), nameof(AudioGlyph), nameof(CanDelete))]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial bool ShowAudioProgress { get; set; }

    [ObservableProperty]
    public partial double AudioProgress { get; set; }

    [ObservableProperty]
    public partial string AudioPositionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AudioDurationText { get; set; } = string.Empty;

    public string AudioAction => $"{(IsPlaying ? ResourceToolkit.GetLocalizedString(StringNames.Pause) : OpenLabel)} · {Name}";
    public string DeleteAction => $"{ResourceToolkit.GetLocalizedString(StringNames.DownloadDeleteFiles)} · {Name}";
    public string ProgressName => $"{ResourceToolkit.GetLocalizedString(StringNames.DownloadAudioPosition)} · {Name}";
    public string AudioGlyph => IsPlaying ? BiliCopilot.UI.Icons.IconGlyph.PauseFilled : BiliCopilot.UI.Icons.IconGlyph.PlayFilled;
    public bool CanDelete => !IsPlaying && Task.CanDeleteOutput(Path);
}

/// <summary>
/// 字幕预览的单条展示行：左列时间码、右列台词.
/// </summary>
internal sealed class SubtitlePreviewEntry(string timeLabel, string text)
{
    public string TimeLabel { get; } = timeLabel;

    public string Text { get; } = text;
}
