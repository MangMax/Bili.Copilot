// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

// A transient Playing notification while mpv primes the output device is not yet playback.
internal readonly record struct ListeningStart(double Position)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public bool HasProgress(double position, bool playing, bool buffering)
        => playing && !buffering && position != Position;
}

internal enum VerseEntranceKind { Rise, Duet, Focus, Fade }

internal readonly record struct ListeningHeader(double Left, double Top, double Right, double ToolsInset, bool Labels, bool WindowButtons);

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
            Math.Min((width - (margin * 2) - 34) * (album ? 0.405 : 0.43), height - inset - (album ? 222 : 287)), 80, album ? 500 : 460);
        return new(inset, margin, side);
    }

    // Keep the mode selector centred on wide windows. If the native caption leaves too
    // little room, put the whole strip below it so its hit targets remain reachable.
    internal static ListeningHeader Header(double width, double left, double right)
    {
        var available = width - left - right;
        if (available < 390 && left + right > 0)
        {
            return new(8, 48, 8, 0, false, width >= 500);
        }

        var centered = available >= 760;
        return new(left + 10, 0, centered ? 10 : right + 10, centered ? right : 0, available >= 650, available >= 500);
    }

    internal bool CanDock(double width, double height)
        => width >= 760 && height - Inset >= 500 && CoverWidth > 0;

    internal static double LyricRowHeight(double width, double height, bool multiline)
        => Math.Round(Math.Clamp(Math.Min(height / (multiline ? 7.5 : 8.5), width * (multiline ? 0.24 : 0.19)),
            multiline ? 64 : 48, multiline ? 116 : 96));

    // Fade whole rows before the viewport clips their text. Keep the centre legible in a one-line window.
    internal static double LineOpacity(double fromCenter, double height, double rowHeight)
    {
        var remaining = (height / 2) - fromCenter;
        var fade = Math.Clamp((remaining - (rowHeight * 0.38)) / (rowHeight * 1.25), 0, 1);
        return Math.Max(fade, Math.Clamp(1 - (fromCenter / rowHeight), 0, 1));
    }

    // Leave time to settle before the next cue, including at higher playback rates.
    internal static double LineTravelMs(double remainingSeconds, double playbackRate, double maximumMs = 680)
    {
        var available = remainingSeconds * 1000 / Math.Clamp(playbackRate, 0.1, 8);
        return available >= 180 ? Math.Min(maximumMs, available * 0.8) : 0;
    }

    internal static float LineDelayFraction(int distanceFromActive)
        => Math.Clamp(distanceFromActive + 2, 0, 5) * 0.036f;

    internal static double LineTravelProgress(double elapsed, int distanceFromActive)
    {
        var delay = LineDelayFraction(distanceFromActive);
        var t = Math.Clamp((elapsed - delay) / (1.0 - delay), 0, 1);
        // Start and settle at rest, with more time spent easing into the final position.
        var remaining = 1 - t;
        return 1 - (remaining * remaining * remaining * remaining * (1 + (4 * t)));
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
