// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Automation;
using Richasy.WinUIKernel.Share.Base;
using System.Security.Cryptography;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 下载按钮.
/// </summary>
public sealed partial class DownloadButton : DownloadButtonBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadButton"/> class.
    /// </summary>
    public DownloadButton() => InitializeComponent();

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        if (ViewModel is not null)
        {
            ViewModel.MetaInitialized -= OnMetaInitialized;
        }
    }

    /// <inheritdoc/>
    protected override async void OnViewModelChanged(DownloadViewModel? oldValue, DownloadViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.MetaInitialized -= OnMetaInitialized;
        }

        if (newValue is null)
        {
            return;
        }

        newValue.MetaInitialized += OnMetaInitialized;
        DownloadFlyout.Items.Clear();
        Btn.IsEnabled = false;
        await newValue.PrepareDownloadsAsync();
        if (ReferenceEquals(ViewModel, newValue))
        {
            Btn.IsEnabled = true;
        }
    }

    private void OnMetaInitialized(object? sender, EventArgs e)
        => DownloadFlyout.Items.Clear();

    private void InitializeDownloadFlyout()
    {
        if (ViewModel is null || ViewModel.Formats is null)
        {
            return;
        }

        static FontIcon CreateIcon(string resourceKey)
            => new()
            {
                FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["BiliIconsFontFamily"],
                FontSize = 14,
                Glyph = (string)Application.Current.Resources[resourceKey],
            };

        var localVersions = ViewModel.GetLocalVersions();
        var formatHeader = MenuFlyoutItemHeader.LoadContent() as MenuFlyoutSeparator;
        formatHeader.Tag = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.Quality);
        DownloadFlyout.Items.Add(formatHeader);
        foreach (var item in ViewModel.Formats)
        {
            var lockReason = ViewModel.IsVipLocked(item)
                ? ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadNeedVip)
                : ViewModel.IsLoginLocked(item)
                    ? ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadNeedLogin)
                    : null;
            var size = ViewModel.EstimateVideoBytes(item);
            var detail = lockReason ?? (size is { } bytes ? bytes.FormatByteSize() : null);
            var local = DownloadViewModel.FindLocalVersion(localVersions, item);
            var id = $"DownloadQuality_{item.Quality}";
            var label = detail is null ? item.Description : $"{item.Description} · {detail}";
            var download = new MenuFlyoutItem
            {
                Text = label,
                MinWidth = ActualWidth,
                Command = lockReason is null ? ViewModel.DownloadWithFormatCommand : null,
                CommandParameter = item,
                IsEnabled = lockReason is null,
                Icon = CreateIcon("IconArrowDownload"),
            };

            if (lockReason is not null)
            {
                AutomationProperties.SetHelpText(download, lockReason);
            }

            if (local is null)
            {
                DownloadFlyout.Items.Add(Identify(download, id));
                continue;
            }

            var actions = new MenuFlyoutSubItem
            {
                Text = $"{item.Description} · {ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.QualityAlreadyDownloaded)}",
                MinWidth = ActualWidth,
                Icon = new FontIcon { FontSize = 12, Glyph = "\uE73E" },
            };
            var play = new MenuFlyoutItem
            {
                Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadPlayLocal),
                Icon = CreateIcon("IconPlayCircle"),
            };
            play.Click += async (_, _) => await ViewModel.PlayLocalVersionAsync(local);
            download.Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadAgain);
            if (lockReason is not null)
            {
                download.Text += $" · {lockReason}";
            }

            actions.Items.Add(Identify(play, $"{id}_Play", $"{play.Text} · {item.Description}"));
            actions.Items.Add(Identify(download, $"{id}_Again", $"{download.Text} · {item.Description}"));
            DownloadFlyout.Items.Add(Identify(actions, id, actions.Text));
        }

        // 「已下载版本」是播放既有文件的入口，不是下载动作，排在清晰度列表之后，
        // 避免用户第一眼看到一个含义含糊的置顶项.
        if (localVersions.Count > 0)
        {
            var localMenu = new MenuFlyoutSubItem { Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadedVersions), Icon = CreateIcon("IconPlayCircle") };
            foreach (var version in localVersions)
            {
                var item = new MenuFlyoutItem { Text = version.Title };
                item.Click += async (_, _) => await ViewModel.PlayLocalVersionAsync(version);
                var fileId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version.Path)).AsSpan(0, 8));
                localMenu.Items.Add(Identify(item, $"DownloadLocalVersion_{fileId}"));
            }

            DownloadFlyout.Items.Add(Identify(localMenu, "DownloadedVersions", localMenu.Text));
        }

        if (ViewModel.Parts is not null || ViewModel.Episodes is not null)
        {
            DownloadFlyout.Items.Add(new MenuFlyoutSeparator());
            var partHeader = MenuFlyoutItemHeader.LoadContent() as MenuFlyoutSeparator;
            partHeader.Tag = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.BatchDownload);
            var allPartsItem = new MenuFlyoutItem
            {
                MinWidth = this.ActualWidth,
                Command = ViewModel.BatchDownloadAllPartsCommand,
                Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadAllParts),
                Icon = CreateIcon("IconArrowDownload"),
            };
            var selectPartsItem = new MenuFlyoutItem
            {
                MinWidth = this.ActualWidth,
                Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.SelectPartsDownload),
                Icon = CreateIcon("IconList"),
            };
            selectPartsItem.Click += (_, _) => ShowPartsSelectionTip();
            DownloadFlyout.Items.Add(partHeader);
            DownloadFlyout.Items.Add(Identify(allPartsItem, "DownloadAllParts"));
            DownloadFlyout.Items.Add(Identify(selectPartsItem, "SelectPartsDownload"));
        }

        DownloadFlyout.Items.Add(new MenuFlyoutSeparator());
        var extraHeader = MenuFlyoutItemHeader.LoadContent() as MenuFlyoutSeparator;
        extraHeader.Tag = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadExtrasGroup);
        DownloadFlyout.Items.Add(extraHeader);
        var downloadCoverItem = new MenuFlyoutItem
        {
            MinWidth = this.ActualWidth,
            Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadCover),
            Command = ViewModel.DownloadCoverCommand,
            Icon = CreateIcon("IconSaveImage"),
        };
        var downloadDanmakuItem = new MenuFlyoutItem
        {
            MinWidth = this.ActualWidth,
            Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadDanmaku),
            Command = ViewModel.DownloadDanmakuCommand,
            Icon = CreateIcon("IconDanmaku"),
        };
        var downloadAudioItem = new MenuFlyoutItem
        {
            MinWidth = this.ActualWidth,
            Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadAudio),
            Command = ViewModel.DownloadAudioOnlyCommand,
            Icon = CreateIcon("IconSpeaker2"),
        };

        DownloadFlyout.Items.Add(Identify(downloadCoverItem, "DownloadCover"));
        DownloadFlyout.Items.Add(Identify(downloadDanmakuItem, "DownloadDanmaku"));
        DownloadFlyout.Items.Add(Identify(downloadAudioItem, "DownloadAudio"));

        var downloadSubtitleItem = new MenuFlyoutItem
        {
            MinWidth = this.ActualWidth,
            Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.DownloadSubtitle),
            Icon = CreateIcon("IconSubtitles"),
        };
        downloadSubtitleItem.Click += async (_, _) => await ViewModel.DownloadSubtitleCoreAsync(XamlRoot);
        DownloadFlyout.Items.Add(Identify(downloadSubtitleItem, "DownloadSubtitle"));
    }

    private static MenuFlyoutItemBase Identify(MenuFlyoutItemBase item, string id, string? name = null)
    {
        AutomationProperties.SetAutomationId(item, id);
        AutomationProperties.SetName(item, name ?? ((MenuFlyoutItem)item).Text);
        return item;
    }

    private void ShowPartsSelectionTip()
    {
        _ = ShowPartsSelectionDialogAsync();
    }

    private async Task ShowPartsSelectionDialogAsync()
    {
        if (ViewModel is null)
        {
            return;
        }

        var dialog = new DownloadPartsSelectionDialog(ViewModel) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var selection = dialog.GetSelection();
        if (string.IsNullOrEmpty(selection))
        {
            return;
        }

        await ViewModel.BatchDownloadWithFormatAsync((selection, dialog.GetSelectedFormat()));
    }

    private void OnBtnClick(object sender, RoutedEventArgs e)
    {
        DownloadFlyout.Items.Clear();
        InitializeDownloadFlyout();
    }
}

/// <summary>
/// 下载按钮基类.
/// </summary>
public abstract class DownloadButtonBase : LayoutUserControlBase<DownloadViewModel>
{
}
