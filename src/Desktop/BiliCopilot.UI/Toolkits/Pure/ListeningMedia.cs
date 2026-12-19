// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>Windows sees a song on its own clock, even when the source is a continuous video.</summary>
internal sealed record ListeningMedia(string Title, string Artist, string Album, double Start, double Duration)
{
    public static ListeningMedia Create(ListeningTrack? track, ListeningSegment? segment, string? query,
        string? part, string? title, string? author, double duration)
    {
        var song = First(track?.Title, segment?.Query, query, part, title);
        var artist = First(track?.Artist, author);
        var length = segment?.Duration ?? (duration > 0 ? duration : track?.Duration ?? 0);
        return new(song, artist, track?.Album ?? string.Empty, segment?.Start ?? 0, Math.Max(0, length));
    }

    public double Position(double sourcePosition) => Math.Clamp(sourcePosition - Start, 0, Duration);

    // Seeking to the exact end of a chapter would switch to the next track.
    public double Seek(double position) => Start + Math.Clamp(position, 0, Math.Max(0, Duration - 0.01));

    private static string First(params ReadOnlySpan<string?> options)
    {
        foreach (var value in options)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }
}
