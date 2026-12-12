// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Richasy.BiliKernel.Models.Media;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Windows.System;
using Windows.UI.Core;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 批量下载的分P/选集选择对话框.
/// </summary>
public sealed partial class DownloadPartsSelectionDialog : ContentDialog
{
    private readonly ObservableCollection<DownloadPartSelectionRow> _rows = [];
    private readonly DownloadViewModel _viewModel;
    private readonly int _selectableCount;
    private bool _updatingSelection;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadPartsSelectionDialog"/> class.
    /// </summary>
    public DownloadPartsSelectionDialog(DownloadViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        BuildQualityOptions(viewModel);
        if (viewModel.Parts is { Count: > 0 } parts)
        {
            foreach (var part in parts)
            {
                var duration = DownloadTransferText.FormatDuration(part.Duration);
                // 分P标题普遍以「系列名(序号)——」开头，而系列名与 P 序号列已经各占一行位置，
                // 原样展示只会让真正区分各集的内容挤进省略号.
                var title = EpisodeTitleTrimmer.Trim(part.Identifier.Title, viewModel.CurrentTitle);
                _rows.Add(new DownloadPartSelectionRow(part.Index, title.Length > 0 ? title : $"P{part.Index}", duration,
                    durationSeconds: part.Duration, downloaded: viewModel.IsPartDownloaded(part.Identifier.Id), fullTitle: part.Identifier.Title));
            }
        }
        else if (viewModel.Episodes is { Count: > 0 } episodes)
        {
            for (var index = 0; index < episodes.Count; index++)
            {
                var episode = episodes[index];
                var duration = DownloadTransferText.FormatDuration(episode.Duration ?? 0);
                var number = episode.Index is > 0 ? episode.Index.Value : index + 1;
                _rows.Add(new DownloadPartSelectionRow(index + 1, episode.Identifier.Title ?? number.ToString(), duration, number, episode.Duration ?? 0,
                    viewModel.IsEpisodeDownloaded(episode.Identifier.Id)));
            }
        }

        // 入口已经是「选择下载」（全集有专门的下载全部），默认不预选任何一集，
        // 避免把武断的第一集塞进下载队列；要大部分时用「全选」再取消少数几集即可.
        foreach (var row in _rows)
        {
            row.PropertyChanged += OnRowPropertyChanged;
        }

        PartList.ItemsSource = _rows;
        _selectableCount = _rows.Count(row => row.IsSelectable);
        var downloaded = _rows.Count - _selectableCount;
        if (downloaded > 0)
        {
            SkipRuleText.Text = string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadSelectionWithExisting), downloaded);
            SkipRuleText.Visibility = Visibility.Visible;
        }

        SelectAllButton.IsEnabled = InvertButton.IsEnabled = QualityBox.IsEnabled = _selectableCount > 0;
        QualityBox.SelectionChanged += (_, _) => UpdateSelectionSummary();
        UpdateSelectionSummary();
    }

    /// <summary>
    /// 清晰度选项（含「自动」项）.
    /// </summary>
    public ObservableCollection<DownloadQualityOption> QualityOptions { get; } = [];

    /// <summary>
    /// 用户选中的 BBDownT 分P表达式.
    /// </summary>
    public string GetSelection()
        => string.Join(",", _rows.Where(row => row.IsSelectable && row.IsSelected).Select(row => row.Index));

    /// <summary>
    /// 用户选择的清晰度；为 <c>null</c> 表示自动（最高可用）.
    /// </summary>
    public PlayerFormatInformation? GetSelectedFormat()
        => (QualityBox.SelectedItem as DownloadQualityOption)?.Format;

    private void BuildQualityOptions(DownloadViewModel viewModel)
    {
        QualityOptions.Add(new(ResourceToolkit.GetLocalizedString(StringNames.DownloadQualityAuto), null));
        if (viewModel.Formats is not null)
        {
            foreach (var format in viewModel.Formats)
            {
                if (viewModel.IsVipLocked(format) || viewModel.IsLoginLocked(format))
                {
                    continue;
                }

                QualityOptions.Add(new(format.Description, format));
            }
        }

        QualityBox.SelectedIndex = 0;
    }

    private void OnPartListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool IsDown(VirtualKey key)
            => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

        if (e.Key is not (VirtualKey.A or VirtualKey.Up or VirtualKey.Down)
            || IsDown(VirtualKey.Shift) || IsDown(VirtualKey.Menu))
        {
            return;
        }

        if (IsDown(VirtualKey.Control))
        {
            if (e.Key == VirtualKey.A)
            {
                e.Handled = true;
                SetSelection(true);
            }

            return;
        }

        if (e.Key == VirtualKey.A || FocusManager.GetFocusedElement(XamlRoot) is not CheckBox current)
        {
            return;
        }

        // 只实现目标行，跳过禁用项；Space 和 Tab 由 CheckBox 和焦点系统处理。
        var index = PartList.GetElementIndex((Grid)current.Parent);
        var step = e.Key == VirtualKey.Down ? 1 : -1;
        for (var next = index + step; index >= 0 && next >= 0 && next < _rows.Count; next += step)
        {
            if (_rows[next].IsSelectable)
            {
                var row = (Grid)PartList.GetOrCreateElement(next);
                var target = (CheckBox)row.FindName("PartCheckBox");
                target.StartBringIntoView();
                e.Handled = target.Focus(FocusState.Keyboard);
                return;
            }
        }
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
        => SetSelection(_rows.Any(row => row.IsSelectable && !row.IsSelected));

    private void OnInvertSelection(object sender, RoutedEventArgs e) => SetSelection(null);

    private void SetSelection(bool? selected)
    {
        // 批量操作只统计一次，避免每次勾选都遍历整个列表。
        _updatingSelection = true;
        try
        {
            foreach (var row in _rows.Where(row => row.IsSelectable))
            {
                row.IsSelected = selected ?? !row.IsSelected;
            }
        }
        finally
        {
            _updatingSelection = false;
            UpdateSelectionSummary();
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_updatingSelection && e.PropertyName == nameof(DownloadPartSelectionRow.IsSelected))
        {
            UpdateSelectionSummary();
        }
    }

    private void UpdateSelectionSummary()
    {
        var selected = _rows.Count(row => row.IsSelected);
        SelectionSummaryText.Text = string.Format(
            ResourceToolkit.GetLocalizedString(StringNames.DownloadSelectedPartsSummary), selected, _selectableCount);
        SelectAllButton.Content = ResourceToolkit.GetLocalizedString(
            selected > 0 && selected == _selectableCount ? StringNames.DeselectAll : StringNames.DownloadSelectAllParts);
        PrimaryButtonText = selected > 0
            ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.DownloadStartWithCount), selected)
            : ResourceToolkit.GetLocalizedString(StringNames.StartDownload);
        IsPrimaryButtonEnabled = selected > 0;
        UpdateEstimateText(selected);
    }

    private void UpdateEstimateText(int selected)
    {
        EstimateSizeText.Visibility = Visibility.Collapsed;
        if (selected == 0)
        {
            return;
        }

        var format = (QualityBox.SelectedItem as DownloadQualityOption)?.Format
            ?? _viewModel.Formats?.FirstOrDefault(item => !_viewModel.IsVipLocked(item) && !_viewModel.IsLoginLocked(item));
        if (format is null)
        {
            return;
        }

        if (_rows.Any(row => row.IsSelected && row.DurationSeconds <= 0))
        {
            return;
        }

        var totalSeconds = _rows.Where(row => row.IsSelected).Sum(row => row.DurationSeconds);
        if (totalSeconds <= 0)
        {
            return;
        }

        if (_viewModel.EstimateVideoBytes(format, totalSeconds) is { } bytes)
        {
            EstimateSizeText.Text = string.Format(
                ResourceToolkit.GetLocalizedString(StringNames.DownloadEstimatedTotalSize),
                bytes.FormatByteSize());
            EstimateSizeText.Visibility = Visibility.Visible;
        }
    }

}

/// <summary>
/// 分P选择行.
/// </summary>
public sealed partial class DownloadPartSelectionRow : ObservableObject
{
    public DownloadPartSelectionRow(int index, string title, string durationLabel, int? episodeNumber = null, double durationSeconds = 0, bool downloaded = false, string? fullTitle = null)
    {
        Index = index;
        Title = title;
        FullTitle = string.IsNullOrWhiteSpace(fullTitle) ? title : fullTitle;
        DurationLabel = durationLabel;
        IndexLabel = episodeNumber is { } number ? $"第{number}集" : $"P{index}";
        DurationSeconds = durationSeconds;
        IsDownloaded = downloaded;
    }

    /// <summary>
    /// 在分P序列中的位置（1 起，与 BBDownT 分P索引一致）.
    /// </summary>
    public int Index { get; }

    public string Title { get; }

    public string FullTitle { get; }

    public string IndexLabel { get; }

    public string DurationLabel { get; }

    /// <summary>
    /// 分P时长（秒），用于估算总下载大小.
    /// </summary>
    public double DurationSeconds { get; }

    /// <summary>
    /// 该分P在本地是否已有下载完成版本；批量补档时帮助用户跳过已有集数.
    /// </summary>
    public bool IsDownloaded { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string AccessibleTitle => IsDownloaded
        ? $"{IndexLabel} {FullTitle} {DurationLabel} {ResourceToolkit.GetLocalizedString(StringNames.QualityAlreadyDownloaded)}"
        : $"{IndexLabel} {FullTitle} {DurationLabel}";

    /// <summary>
    /// 是否可交互勾选：已下载的行只读.
    /// </summary>
    public bool IsSelectable => !IsDownloaded;
}

/// <summary>
/// 批量下载的清晰度选项；<see cref="Format"/> 为 <c>null</c> 表示自动.
/// </summary>
public sealed class DownloadQualityOption(string label, PlayerFormatInformation? format)
{
    public string Label { get; set; } = label;

    public PlayerFormatInformation? Format { get; set; } = format;
}
