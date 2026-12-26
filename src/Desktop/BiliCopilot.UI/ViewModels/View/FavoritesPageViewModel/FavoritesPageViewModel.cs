// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Pages.Overlay;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 收藏页面视图模型.
/// </summary>
public sealed partial class FavoritesPageViewModel : LayoutPageViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FavoritesPageViewModel"/> class.
    /// </summary>
    public FavoritesPageViewModel(
        IFavoriteService service,
        ILogger<FavoritesPageViewModel> logger)
    {
        _service = service;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override string GetPageKey() => nameof(FavoritesPage);

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (IsLoading)
            return;

        if (Sections.Count == 0 || _folderState == SectionListState.Unavailable)
            await RefreshAsync();
        else
            RestoreSelection();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading)
            return;

        IsLoading = true;
        var folders = new List<IFavoriteSectionDetailViewModel>();
        try
        {
            var (groups, defaultGroup) = await _service.GetVideoFavoriteGroupsAsync();
            var primary = new VideoFavoriteSectionDetailViewModel(defaultGroup.Folder, _service);
            primary.InjectFirstPageData(defaultGroup);
            folders.Add(primary);
            foreach (var folder in groups.SelectMany(group => group.Folders))
            {
                folders.Add(folder.IsUgcSeason == true
                    ? new UgcSeasonFavoriteSectionDetailViewModel(folder, _service)
                    : new VideoFavoriteSectionDetailViewModel(folder, _service));
            }

            _folderState = groups.Any(group => !group.IsMine && group.Folders.Count < group.TotalCount)
                ? SectionListState.Partial : SectionListState.Complete;
        }
        catch (Exception ex)
        {
            _folderState = SectionListState.Unavailable;
            _logger.LogError(ex, "初始化视频收藏夹失败");
            this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.FavoriteFoldersLoadFailed), InfoType.Error));
            if (Sections.Count > 0)
                return;

            folders.Clear();
        }
        finally
        {
            IsLoading = false;
        }

        CurrentSection = null;
        Sections.Clear();
        Sections.Add(new PgcFavoriteSectionDetailViewModel(PgcFavoriteType.Anime, _service));
        Sections.Add(new PgcFavoriteSectionDetailViewModel(PgcFavoriteType.Cinema, _service));
        foreach (var folder in folders)
            Sections.Add(folder);

        RestoreSelection();
    }

    private static string SectionId(IFavoriteSectionDetailViewModel section) => section switch
    {
        PgcFavoriteSectionDetailViewModel pgc => $"pgc_{pgc.Type}",
        VideoFavoriteSectionDetailViewModel video => $"video_{video.Data.Id}",
        UgcSeasonFavoriteSectionDetailViewModel ugc => $"ugc_{ugc.Data.Id}",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    [RelayCommand]
    private void SelectSection(IFavoriteSectionDetailViewModel? vm)
    {
        if (vm is null || ReferenceEquals(vm, CurrentSection) || !Sections.Any(item => ReferenceEquals(item, vm)))
            return;

        SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedFavoriteSection, SectionId(vm));
        Activate(vm);
    }

    private void RestoreSelection()
    {
        var preferred = SettingsToolkit.ReadLocalSetting(SettingNames.LastSelectedFavoriteSection, string.Empty);
        var (section, replacement) = SectionSelection.Restore(Sections, preferred, SectionId, _folderState);
        if (replacement is not null)
            SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedFavoriteSection, replacement);

        Activate(section);
        SectionInitialized?.Invoke(this, EventArgs.Empty);
    }

    private void Activate(IFavoriteSectionDetailViewModel? section)
    {
        if (ReferenceEquals(section, CurrentSection))
            return;

        CurrentSection = section;
        section?.TryFirstLoadCommand.Execute(default);
    }
}
