// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>Slider positions correspond to the centre of the thumb, including at both ends.</summary>
internal readonly record struct ListeningTimelineLayout(double Width, double ThumbWidth, double Duration)
{
    private double Travel => Width - ThumbWidth;

    public double TimeAt(double x)
        => Travel > 0 && Duration > 0 ? Math.Clamp((x - (ThumbWidth / 2)) / Travel, 0, 1) * Duration : 0;

    public List<(double Left, double Width)> Spans(ListeningProgram? program)
    {
        List<(double Left, double Width)> spans = [];
        if (program is not { Songs.Length: > 1 } || Travel <= 0 || !double.IsFinite(Duration) || Duration <= 0)
        {
            return spans;
        }

        // Keep the intro, interludes and outro seekable. Coalesce cuts too close to
        // distinguish at this size without moving any of the remaining boundaries.
        var gap = Math.Clamp(Travel / program.Songs.Length / 6, 1.5, 3);
        var width = Width;
        var inset = ThumbWidth / 2;
        var scale = Travel / Duration;
        var duration = Duration;
        var left = 0d;
        foreach (var song in program.Songs)
        {
            Cut(song.Start);
            Cut(song.End);
        }

        if (left > 0)
        {
            spans.Add((left, Width - left));
        }

        return spans;

        void Cut(double time)
        {
            if (!double.IsFinite(time) || time <= 0 || time >= duration)
            {
                return;
            }

            // Do not promote a sub-pixel timestamp offset at either edge into a
            // separate segment just because the thumb has an inset.
            if (time * scale < 2 || (duration - time) * scale < 2)
            {
                return;
            }

            var x = inset + (time * scale);
            var right = x - (gap / 2);
            if (right - left < 2 || width - x - (gap / 2) < 2)
            {
                return;
            }

            spans.Add((left, right - left));
            left = x + (gap / 2);
        }
    }
}
