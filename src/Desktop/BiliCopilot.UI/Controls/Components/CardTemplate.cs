// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Icons;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace BiliCopilot.UI.Controls.Components;

internal static class CardTemplate
{
    internal static void BindClick<T>(ref T? button, DependencyObject? part, RoutedEventHandler handler)
        where T : ButtonBase
    {
        if (button is not null)
        {
            button.Click -= handler;
        }

        button = part as T;
        if (button is not null)
        {
            button.Click += handler;
        }
    }

    internal static MenuFlyoutItem ListenItem(string command)
    {
        var item = new MenuFlyoutItem
        {
            Text = ResourceToolkit.GetLocalizedString(StringNames.ListeningMode),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = IconGlyph.MusicNote2 },
            Tag = command,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, "ListenFromVideoCard");
        return item;
    }

    internal static MenuFlyoutItem MenuItem(StringNames label, string glyph, string command)
        => new()
        {
            Text = ResourceToolkit.GetLocalizedString(label),
            Icon = new FontIcon { FontFamily = IconGlyph.FontFamily, Glyph = glyph },
            Tag = command,
        };
}
