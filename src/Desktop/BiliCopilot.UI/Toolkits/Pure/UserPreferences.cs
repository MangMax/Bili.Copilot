// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;

namespace BiliCopilot.UI.Toolkits;

internal static class UserPreferences
{
    internal static bool ShowSearchRecommend => SettingsToolkit.ReadLocalSetting(SettingNames.ShowSearchRecommend, false);

    internal static double MaxCacheSeconds => SettingsToolkit.ReadLocalSetting(SettingNames.MaxCacheSeconds, 300d);
}
