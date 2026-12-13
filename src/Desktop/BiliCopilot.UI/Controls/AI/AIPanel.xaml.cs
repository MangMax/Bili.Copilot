// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.AI;

/// <summary>
/// AI 面板.
/// </summary>
public sealed partial class AIPanel : AIControlBase
{
    private void OnReviewLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && ViewModel?.IsReviewing == true && ReviewFocusTarget is { IsLoaded: true })
        {
            button.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AIPanel"/> class.
    /// </summary>
    public AIPanel() => InitializeComponent();

    internal Control? ReviewFocusTarget { get; set; }

    // 确认区在命令执行后会卸载，先将焦点交还给所在页签。
    private void OnReviewAction(object sender, RoutedEventArgs e)
        => ReviewFocusTarget?.Focus(FocusState.Programmatic);
}
