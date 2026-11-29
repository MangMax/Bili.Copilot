// Copyright (c) Bili Copilot. All rights reserved.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace BiliCopilot.UI.Toolkits;

internal static class Mp4EmbeddedCover
{
    internal static (Uri? Cover, string? Fingerprint) Read(string path)
    {
        if (!Path.GetExtension(path).Equals(".m4a", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            return default;
        }

        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                return default;

            var directory = Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalCacheFolder.Path, "ImageExCache", "EmbeddedCovers");
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(file.FullName)));
            var cachePath = Path.Combine(directory, key + ".image");
            if (File.Exists(cachePath) && File.GetLastWriteTimeUtc(cachePath) == file.LastWriteTimeUtc)
            {
                using var cachedImage = File.OpenRead(cachePath);
                return (new Uri(cachePath), Convert.ToHexString(SHA256.HashData(cachedImage)));
            }

            using var source = File.OpenRead(file.FullName);
            if (!FindBox(source, source.Length, "moov"u8, out var end)
                || !FindBox(source, end, "udta"u8, out end)
                || !FindBox(source, end, "meta"u8, out end)
                || end - source.Position < 4)
            {
                return default;
            }

            source.Position += 4; // FullBox version and flags.
            if (!FindBox(source, end, "ilst"u8, out end)
                || !FindBox(source, end, "covr"u8, out end)
                || !FindBox(source, end, "data"u8, out end))
            {
                return default;
            }

            // A metadata value starts with its type and locale before the image.
            var length = end - source.Position - 8;
            if (length is <= 0 or > 16 * 1024 * 1024)
                return default;

            source.Position += 8;
            var image = new byte[(int)length];
            source.ReadExactly(image);
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(cachePath, image);
            File.SetLastWriteTimeUtc(cachePath, file.LastWriteTimeUtc);
            return (new Uri(cachePath), Convert.ToHexString(SHA256.HashData(image)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private static bool FindBox(Stream source, long parentEnd, ReadOnlySpan<byte> type, out long end)
    {
        Span<byte> header = stackalloc byte[8];
        while (parentEnd - source.Position >= header.Length)
        {
            var start = source.Position;
            source.ReadExactly(header);
            var matches = header[4..].SequenceEqual(type);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1 && parentEnd - source.Position >= header.Length)
            {
                source.ReadExactly(header);
                size = BinaryPrimitives.ReadUInt64BigEndian(header);
            }
            else if (size == 0)
            {
                size = (ulong)(parentEnd - start);
            }

            if (size < (ulong)(source.Position - start) || size > (ulong)(parentEnd - start))
                break;

            end = start + (long)size;
            if (matches)
                return true;

            source.Position = end;
        }

        end = 0;
        return false;
    }
}
