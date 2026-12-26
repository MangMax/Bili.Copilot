// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using Richasy.WinUIKernel.Share.Toolkits;

namespace BiliCopilot.UI.Toolkits;

/// <summary>自动识曲授权跟随播放器所属账户，旧的全局开关不代表任何账户已授权。</summary>
internal sealed class ListeningSongConsent(ISettingsToolkit settings, Func<long?> ownerUid)
{
    private string? Key => ownerUid() is long uid && uid > 0
        ? FormattableString.Invariant($"{nameof(SettingNames.AutoIdentifyListeningSong)}_{uid}")
        : null;

    public bool CanConfigure => Key is not null;

    public bool Enabled
    {
        get => Key is { } key && settings.ReadLocalSetting<object>(key, false) is true;
        set
        {
            if (Key is { } key)
            {
                settings.WriteLocalSetting(key, value);
            }
        }
    }
}
