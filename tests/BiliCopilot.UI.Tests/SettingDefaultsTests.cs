using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Richasy.WinUIKernel.Share.Toolkits;

namespace Microsoft.Windows.Storage
{
    public class ApplicationDataContainer
    {
        public Dictionary<string, object> Values { get; } = [];
    }

    public class ApplicationData
    {
        public static ApplicationData GetDefault() => throw new InvalidOperationException();

        public ApplicationDataContainer LocalSettings { get; } = new();
    }
}

namespace BiliCopilot.UI.Tests
{
    public class SettingDefaultsTests
    {
        [Fact]
        public void ReadingAMissingKeyDoesNotTurnTheFallbackIntoAUserPreference()
        {
            var settings = new MemorySettings();
            Assert.False(settings.ReadLocalSetting("recommend", false));
            Assert.False(settings.IsSettingKeyExist("recommend"));
            Assert.True(settings.ReadLocalSetting("recommend", true));
            settings.WriteLocalSetting("recommend", false);
            Assert.False(settings.ReadLocalSetting("recommend", true));
        }

        [Fact]
        public void SearchAndPlayerRespectPreferencesAndUseTheSettingsPageDefaults()
        {
            var previous = NavigationTestServices.Settings.Value;
            try
            {
                NavigationTestServices.Settings.Value = [];
                Assert.False(UserPreferences.ShowSearchRecommend);
                Assert.Equal(300d, UserPreferences.MaxCacheSeconds);
                NavigationTestServices.Settings.Value[SettingNames.MaxCacheSeconds] = 360d;
                NavigationTestServices.Settings.Value[SettingNames.ShowSearchRecommend] = true;
                Assert.Equal(360d, UserPreferences.MaxCacheSeconds);
                Assert.True(UserPreferences.ShowSearchRecommend);
            }
            finally
            {
                NavigationTestServices.Settings.Value = previous;
            }
        }

        private sealed class MemorySettings : SharedSettingsToolkit
        {
            private readonly Microsoft.Windows.Storage.ApplicationDataContainer _container = new();

            protected override Microsoft.Windows.Storage.ApplicationDataContainer GetSettingContainer() => _container;
        }
    }
}
