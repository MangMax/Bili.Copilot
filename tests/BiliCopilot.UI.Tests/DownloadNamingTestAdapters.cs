namespace BBDownT
{
    // UI tests run without the download engine.
    public enum DownloadNamingProfile { Standard, Creator, MediaLibrary, Legacy }
}

namespace BiliCopilot.UI.ViewModels.View
{
    public sealed partial class SettingsPageViewModel
    {
        public bool UseExternalBBDown { get; set; }
    }
}
