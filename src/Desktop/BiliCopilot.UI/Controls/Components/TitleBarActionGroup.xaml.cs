// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.UI.Xaml.Markup;

namespace BiliCopilot.UI.Controls.Components;

[ContentProperty(Name = nameof(Items))]
public sealed partial class TitleBarActionGroup : UserControl
{
    public static readonly DependencyProperty IsGroupedProperty = DependencyProperty.Register(
        nameof(IsGrouped), typeof(bool), typeof(TitleBarActionGroup), new PropertyMetadata(true));

    public TitleBarActionGroup() => InitializeComponent();

    public UIElementCollection Items => Actions.Children;

    public bool IsGrouped
    {
        get => (bool)GetValue(IsGroupedProperty);
        set => SetValue(IsGroupedProperty, value);
    }

    private static double GetSpacing(bool isGrouped) => isGrouped ? 2 : 6;
}
