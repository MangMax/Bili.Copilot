// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Controls.Settings;

public sealed partial class ListeningSettingControl : SettingsPageControlBase
{
    private ListeningPreferences Pref { get; } = ListeningPreferences.Current;

    public ListeningSettingControl() => InitializeComponent();

    private async void OnReset()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = ResourceToolkit.GetLocalizedString(StringNames.ListenReset),
            Content = ResourceToolkit.GetLocalizedString(StringNames.ListenResetConfirm),
            PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.ListenResetButton),
            CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.AutoIdentifyListeningSong = false;
            Pref.Reset();
        }
    }
}
