using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadNamingTests
{
    [Fact]
    public void SelectionPersistsAndUpdatesTheExampleAndNextRead()
    {
        NavigationTestServices.Settings.Value = new();
        var settings = new SettingsPageViewModel();
        Assert.Equal(DownloadNamingProfile.Creator, settings.SelectedDownloadNaming.Profile);
        Assert.Equal(settings.DownloadNamingOptions[0], settings.SelectedDownloadNaming);
        Assert.Equal(Enum.GetValues<DownloadNamingProfile>(), settings.DownloadNamingOptions.Select(o => o.Profile).Order());
        foreach (var option in settings.DownloadNamingOptions.OrderByDescending(o => o.Profile))
        {
            Assert.PropertyChanged(settings, nameof(settings.DownloadNamingDescription), () => { settings.SelectedDownloadNaming = option; });
            Assert.Contains(option.Example.ToString(), settings.DownloadNamingDescription);
            Assert.Equal(option.Profile, DownloadNamingSettings.ReadProfile());
            Assert.Equal(option, new SettingsPageViewModel().SelectedDownloadNaming);
        }

        settings.UseExternalBBDown = true;
        Assert.Equal(nameof(StringNames.DownloadNamingExternal), settings.DownloadNamingDescription);
        SettingsToolkit.WriteLocalSetting(SettingNames.DownloadNamingProfile, (DownloadNamingProfile)99);
        Assert.Equal(DownloadNamingProfile.Creator, DownloadNamingSettings.ReadProfile());
    }

    [Fact]
    public void CollectionNumberIsOneBasedWithinTheMatchingSeason()
    {
        static VideoInformation Video(string id) => new(new MediaIdentifier(id, id, null), null!);
        VideoSeason[] seasons = [new("1", "A", [Video("a")]), new("2", "B", [Video("b"), Video("c")])];
        Assert.Equal(new DownloadCollection("A", "1", 1), DownloadCollection.Find(seasons, "a"));
        Assert.Equal(new DownloadCollection("B", "2", 2), DownloadCollection.Find(seasons, "c"));
        Assert.Null(DownloadCollection.Find(seasons, "other"));
        Assert.Null(DownloadCollection.Find(null, "c"));
    }
}
