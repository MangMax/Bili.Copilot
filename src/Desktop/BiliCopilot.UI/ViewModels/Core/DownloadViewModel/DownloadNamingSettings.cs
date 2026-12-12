// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.ViewModels.Core;

internal static class DownloadNamingSettings
{
    internal static DownloadNamingProfile ReadProfile()
    {
        const DownloadNamingProfile defaultProfile = DownloadNamingProfile.Creator;
        var profile = SettingsToolkit.ReadLocalSetting(SettingNames.DownloadNamingProfile, defaultProfile);
        return Enum.IsDefined(profile) ? profile : defaultProfile;
    }
}

internal sealed record DownloadCollection(string Title, string Id, int Index)
{
    internal static DownloadCollection? Find(IEnumerable<VideoSeason>? seasons, string? videoId)
    {
        if (seasons is null || string.IsNullOrWhiteSpace(videoId))
        {
            return null;
        }

        foreach (var season in seasons)
        {
            for (var i = 0; i < season.Videos.Count; i++)
            {
                if (season.Videos[i].Identifier.Id == videoId)
                {
                    return new(season.Title, season.Id, i + 1);
                }
            }
        }

        return null;
    }
}
