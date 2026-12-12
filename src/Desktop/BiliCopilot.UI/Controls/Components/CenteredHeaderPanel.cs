// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Components;

/// <summary>Uses Grid.Column 0 for the title, 1 for centered tabs and 2 for trailing actions.</summary>
public sealed partial class CenteredHeaderPanel : Panel
{
    private const double Gap = 12;
    private const double RowGap = 8;
    private double _inset;
    private double _firstHeight;
    private double _actionsHeight;
    private bool _wrap;

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        var title = MeasureColumn(0, width);
        var actions = MeasureColumn(2, width);
        _inset = Math.Max(title.Width, actions.Width) + Gap;
        var room = Math.Max(0, width - (2 * _inset));
        // Long partition lists already scroll. Keep a useful viewport before moving actions down.
        var tabs = MeasureColumn(1, room >= 240 ? room : width);
        _wrap = tabs.Width > room && actions.Width > 0;
        if (_wrap)
        {
            _inset = title.Width + Gap;
        }

        var tabWidth = Math.Max(0, width - (2 * _inset));
        if (tabs.Width > tabWidth)
        {
            tabs = MeasureColumn(1, tabWidth);
        }

        _firstHeight = Math.Max(title.Height, tabs.Height);
        _actionsHeight = actions.Height;
        var height = _wrap ? _firstHeight + RowGap + _actionsHeight : Math.Max(_firstHeight, _actionsHeight);
        var desiredWidth = Math.Max(actions.Width, tabs.Width + (2 * _inset));
        return new(Math.Min(width, desiredWidth), height + 16);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width;
        var height = _wrap ? _firstHeight : finalSize.Height;
        var top = _wrap ? (finalSize.Height - _firstHeight - RowGap - _actionsHeight) / 2 : 0;
        foreach (FrameworkElement child in Children)
        {
            var size = child.DesiredSize;
            child.Arrange(Grid.GetColumn(child) switch
            {
                1 => new Rect(_inset, top, Math.Max(0, width - (2 * _inset)), height),
                2 when _wrap => new Rect(width - size.Width, top + height + RowGap, size.Width, _actionsHeight),
                2 => new Rect(width - size.Width, top, size.Width, height),
                _ => new Rect(0, top, size.Width, height),
            });
        }

        return finalSize;
    }

    private Size MeasureColumn(int column, double width)
    {
        var result = new Size();
        foreach (FrameworkElement child in Children)
        {
            if (Grid.GetColumn(child) != column || child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new(width, double.PositiveInfinity));
            result.Width = Math.Max(result.Width, child.DesiredSize.Width);
            result.Height = Math.Max(result.Height, child.DesiredSize.Height);
        }

        return result;
    }
}
