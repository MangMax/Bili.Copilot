// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal enum CommentPictureKind
{
    Still,
    Gif,
    Video,
}

internal static class CommentPictureMedia
{
    // play_gif_thumbnail is also set for ordinary PNG/JPEG comments.
    // Only use the original resource supplied by the API, never a derived video URL.
    public static CommentPictureKind Classify(Uri? source)
    {
        if (source is not { IsAbsoluteUri: true } || source.Scheme is not ("http" or "https"))
        {
            return CommentPictureKind.Still;
        }

        return Path.GetExtension(source.AbsolutePath).ToLowerInvariant() switch
        {
            ".gif" => CommentPictureKind.Gif,
            _ when IsVideoPath(source) => CommentPictureKind.Video,
            _ => CommentPictureKind.Still,
        };
    }

    public static Uri? BitmapUri(Uri? uri)
        => uri is { IsAbsoluteUri: true } && !IsVideoPath(uri) ? uri : null;

    private static bool IsVideoPath(Uri uri)
        => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".mp4" or ".mov";

    // Only inspect extension blocks before the first frame. Never search pixel data for byte patterns.
    public static void LoopGif(Span<byte> bytes)
    {
        if (bytes.Length < 13 || !bytes.StartsWith("GIF89a"u8))
        {
            return;
        }

        var offset = 13 + ((bytes[10] & 0x80) == 0 ? 0 : 6 << (bytes[10] & 7));
        while (offset + 2 < bytes.Length && bytes[offset] == 0x21)
        {
            var extension = bytes[offset..];
            if (extension.Length >= 19 && extension[1] == 0xff && extension[2] == 11
                && (extension[3..14].SequenceEqual("NETSCAPE2.0"u8) || extension[3..14].SequenceEqual("ANIMEXTS1.0"u8))
                && extension[14] == 3 && extension[15] == 1 && extension[18] == 0)
            {
                extension[16..18].Clear();
                return;
            }

            offset += 2;
            while (offset < bytes.Length && bytes[offset] != 0)
            {
                offset += 1 + bytes[offset];
            }

            offset++;
        }
    }

    public static bool Intersects(double left, double top, double right, double bottom, double width, double height)
        => Math.Max(0, left) < Math.Min(width, right) && Math.Max(0, top) < Math.Min(height, bottom);
}
