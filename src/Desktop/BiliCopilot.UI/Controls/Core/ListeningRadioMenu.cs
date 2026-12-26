// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Core;

internal static class ListeningRadioMenu
{
    public static void Bind(Button button, Func<int?> selectedIndex, Action<int> select)
    {
        var menu = (MenuFlyout)button.Flyout;
        var items = menu.Items.Cast<RadioMenuFlyoutItem>().ToArray();
        menu.Opening += (_, _) =>
        {
            var selected = selectedIndex();
            for (var i = 0; i < items.Length; i++)
            {
                items[i].IsChecked = i == selected;
            }
        };

        for (var i = 0; i < items.Length; i++)
        {
            var index = i;
            items[i].Click += (_, _) => select(index);
        }
    }
}
