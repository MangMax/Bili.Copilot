// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.AI;

public sealed partial class AIModelButton : AIControlBase
{
    private bool _opening;

    public AIModelButton() => InitializeComponent();

    private async void OnChoose(object sender, RoutedEventArgs args)
    {
        if (_opening || ViewModel is not { CanChangeModel: true } owner)
        {
            return;
        }

        _opening = true;
        var generation = owner.VideoGeneration;
        bool Current() => IsLoaded && owner == ViewModel && owner.VideoGeneration == generation;
        try
        {
            var state = await owner.LoadModelsAsync();
            if (!Current() || XamlRoot is null)
            {
                return;
            }

            var dialog = new AIModelDialog(state, owner.LocalModel) { XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
            var result = await dialog.ShowAsync();
            if (Current() && result != ContentDialogResult.None)
            {
                await owner.SelectModelAsync(result == ContentDialogResult.Secondary ? null : dialog.Choice);
            }
        }
        catch (Exception)
        {
            if (Current())
            {
                this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.ModelSettingsError), InfoType.Warning));
            }
        }
        finally
        {
            _opening = false;
        }
    }
}
