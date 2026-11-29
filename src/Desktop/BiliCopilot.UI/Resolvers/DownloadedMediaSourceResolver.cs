// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Richasy.MpvKernel.Core.Models;
using Richasy.MpvKernel.Player;
using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.Resolvers;

internal sealed class DownloadedMediaSourceResolver(string path, string title) : MediaSourceResolverBase
{
    public override Task<MpvMediaSource> GetSourceAsync()
        => Task.FromResult(new MpvMediaSource(path, path, title, new MpvPlayOptions
        {
            WindowHandle = WindowHandle,
            InitialVolume = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerVolume, 100d),
            InitialSpeed = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerSpeed, 1d),
            MediaName = title,
        }));

    public override IMpvMediaSourceResolver Clone() => new DownloadedMediaSourceResolver(path, title);
}
