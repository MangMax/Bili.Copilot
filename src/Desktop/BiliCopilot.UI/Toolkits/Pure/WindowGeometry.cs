// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>A physical-pixel window origin.</summary>
internal readonly record struct WindowPoint(int X, int Y)
{
    public string ToSetting() => FormattableString.Invariant($"{X},{Y}");

    public static WindowPoint? ParseSetting(string value)
    {
        var coordinates = value.Split(',');
        return coordinates.Length == 2
            && int.TryParse(coordinates[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var x)
            && int.TryParse(coordinates[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var y)
            ? new WindowPoint(x, y)
            : null;
    }
}

/// <summary>A physical-pixel window rectangle.</summary>
internal readonly record struct WindowRect(int X, int Y, int Width, int Height)
{
    public static WindowRect Restore(WindowPoint displayOrigin, WindowRect workArea, WindowPoint saved,
        double widthDip, double heightDip, double scale)
    {
        // DisplayArea.WorkArea is relative to the display. Saved positions use desktop coordinates.
        var left = displayOrigin.X + workArea.X;
        var top = displayOrigin.Y + workArea.Y;
        var width = Fit(widthDip, workArea.Width);
        var height = Fit(heightDip, workArea.Height - 20);
        if (saved != default && saved.X >= left && saved.Y >= top
            && (long)saved.X + width <= (long)left + workArea.Width
            && (long)saved.Y + height <= (long)top + workArea.Height)
        {
            return new(saved.X, saved.Y, width, height);
        }

        return new(left + ((workArea.Width - width) / 2), top + ((workArea.Height - height) / 2), width, height);

        int Fit(double size, int limit)
            => (int)Math.Clamp(size > 0 ? Math.Round(size * scale) : limit, 1, Math.Max(1, limit));
    }

    public override string ToString()
        => FormattableString.Invariant($"{X},{Y},{Width},{Height}");
}

internal enum ListeningMiniMode { Compact, Lyrics, Queue }

internal readonly record struct ListeningMiniLayout(ListeningMiniMode Mode, int Width, int Height)
{
    public static ListeningMiniLayout Create(ListeningMiniMode mode, double scale, double width = 388, double queueHeight = 456)
    {
        var height = mode switch
        {
            ListeningMiniMode.Lyrics => 248,
            ListeningMiniMode.Queue => queueHeight,
            _ => 138,
        };
        return new(mode, (int)Math.Round(width * scale), (int)Math.Round(height * scale));
    }
}

/// <summary>The three logical presentation modes of a player window.</summary>
internal enum WindowPresentationMode
{
    Ordinary,
    CompactOverlay,
    FullScreen,
}
