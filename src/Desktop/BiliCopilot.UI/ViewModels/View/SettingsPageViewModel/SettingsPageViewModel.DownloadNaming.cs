// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;

namespace BiliCopilot.UI.ViewModels.View;

public sealed record DownloadNamingOption(DownloadNamingProfile Profile, StringNames Name, StringNames Example)
{
    public string Label => ResourceToolkit.GetLocalizedString(Name);
}

public sealed partial class SettingsPageViewModel
{
    private DownloadNamingOption? _selectedDownloadNaming;

    public List<DownloadNamingOption> DownloadNamingOptions { get; } =
    [
        new(DownloadNamingProfile.Creator, StringNames.DownloadNamingCreator, StringNames.DownloadNamingCreatorExample),
        new(DownloadNamingProfile.Standard, StringNames.DownloadNamingStandard, StringNames.DownloadNamingStandardExample),
        new(DownloadNamingProfile.MediaLibrary, StringNames.DownloadNamingMediaLibrary, StringNames.DownloadNamingMediaLibraryExample),
        new(DownloadNamingProfile.Legacy, StringNames.DownloadNamingLegacy, StringNames.DownloadNamingLegacyExample),
    ];

    public DownloadNamingOption SelectedDownloadNaming
    {
        get
        {
            if (_selectedDownloadNaming is null)
            {
                var profile = DownloadNamingSettings.ReadProfile();
                _selectedDownloadNaming = DownloadNamingOptions.First(option => option.Profile == profile);
            }

            return _selectedDownloadNaming;
        }

        set
        {
            if (value is not null && SetProperty(ref _selectedDownloadNaming, value))
            {
                SettingsToolkit.WriteLocalSetting(SettingNames.DownloadNamingProfile, value.Profile);
                OnPropertyChanged(nameof(DownloadNamingDescription));
            }
        }
    }

    public string DownloadNamingDescription => UseExternalBBDown
        ? ResourceToolkit.GetLocalizedString(StringNames.DownloadNamingExternal)
        : ResourceToolkit.GetLocalizedString(SelectedDownloadNaming.Example) + Environment.NewLine
            + ResourceToolkit.GetLocalizedString(StringNames.DownloadNamingScope);
}
