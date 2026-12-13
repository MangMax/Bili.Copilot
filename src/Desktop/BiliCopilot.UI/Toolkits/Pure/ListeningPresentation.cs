// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal readonly record struct ListeningPresentation(double Inset, double Margin, double CoverWidth)
{
    // Source metadata rounds durations to whole seconds. Match the list without
    // ever changing the actual seek range or masking a shorter preview stream.
    internal static double DisplayDuration(double actual, int listed)
        => actual > 0 && listed > 0 && Math.Abs(listed - actual) < 2 ? listed : actual;

    internal static ListeningPresentation Measure(double width, double height, bool workspace, bool album)
    {
        var inset = workspace ? 0 : 46;
        var margin = width >= 850 ? Math.Min(width * 0.05, 78) : width >= 580 ? 22 : 8;
        // Reserve extra space for the record on the album page and for the byline in lyrics mode.
        var side = width < 680 || height < 397 ? 0 : Math.Clamp(
            Math.Min((width - (margin * 2) - 34) * (album ? 0.405 : 0.45), height - inset - (album ? 222 : 287)), 80, 425);
        return new(inset, margin, side);
    }

    // A short interpolation fills the gaps between mpv notifications. Buffering and pause freeze the clock.
    internal static double LyricPosition(double sample, double rate, long ageMs, bool playing, double offset)
    {
        // mpv can settle a fraction of a millisecond before a requested cue while paused.
        // Match the precision of the parsed time tags before looking up the current line.
        var advance = playing ? Math.Clamp(ageMs, 0, 200) * rate / 1000 : 0;
        return Math.Round(sample + advance + offset, 3);
    }
}
