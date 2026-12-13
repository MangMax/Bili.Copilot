// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using Windows.UI.Core;

namespace BiliCopilot.UI.Controls.AI;

/// <summary>
/// AI 底部.
/// </summary>
public sealed partial class AIFooter : AIControlBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AIFooter"/> class.
    /// </summary>
    public AIFooter() => InitializeComponent();

    private void OnMorePromptButtonClick(object sender, RoutedEventArgs e)
        => FlyoutBase.ShowAttachedFlyout((FrameworkElement)sender);

    private void OnInputBoxPreviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter ||
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0)
        {
            return;
        }

        e.Handled = true;
        var send = ViewModel.SendQuestionCommand;
        if (send.CanExecute(null))
        {
            send.Execute(null);
        }
    }

    private void OnQuickItemClick(object sender, RoutedEventArgs e)
        => MorePromptFlyout.Hide();
}
