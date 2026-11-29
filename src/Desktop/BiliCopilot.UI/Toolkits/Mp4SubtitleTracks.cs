// Copyright (c) Bili Copilot. All rights reserved.

using System.Buffers.Binary;

namespace BiliCopilot.UI.Toolkits;

internal static class Mp4SubtitleTracks
{
    internal static bool ContainsSubtitles(string path)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Scan(stream, stream.Length, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool Scan(Stream stream, long end, int depth)
    {
        Span<byte> header = stackalloc byte[8];
        while (end - stream.Position >= header.Length)
        {
            var start = stream.Position;
            stream.ReadExactly(header);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            if (size == 1)
            {
                if (end - stream.Position < header.Length) return false;
                stream.ReadExactly(header);
                size = BinaryPrimitives.ReadUInt64BigEndian(header);
            }
            else if (size == 0)
            {
                size = (ulong)(end - start);
            }

            if (size < (ulong)(stream.Position - start) || size > (ulong)(end - start)) return false;
            var boxEnd = start + (long)size;
            // ISO BMFF track handler is inside moov/trak/mdia/hdlr.
            if ((depth, type) is (0, 0x6D6F6F76) or (1, 0x7472616B) or (2, 0x6D646961))
            {
                if (Scan(stream, boxEnd, depth + 1)) return true;
            }
            else if (depth == 3 && type == 0x68646C72 && boxEnd - stream.Position >= 12)
            {
                stream.Position += 8;
                stream.ReadExactly(header[..4]);
                var handler = BinaryPrimitives.ReadUInt32BigEndian(header);
                // A text handler can be an FFmpeg chapter track.
                if (handler is 0x7362746C or 0x73756274 or 0x636C6370)
                {
                    return true;
                }
            }

            stream.Position = boxEnd;
        }

        return false;
    }
}
