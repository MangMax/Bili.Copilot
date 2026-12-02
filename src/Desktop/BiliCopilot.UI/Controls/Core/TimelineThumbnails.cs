// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Extensions;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace BiliCopilot.UI.Controls.Core;

/// <summary>One playback session's storyboard or local clip, loaded on first hover.</summary>
internal sealed class TimelineThumbnails(string source)
{
    private sealed record Storyboard(int[] Times, string[] Sheets, int Columns, int Rows, int Width, int Height);

    private Storyboard? _board;
    private bool _boardLoaded;
    private (int Index, byte[] Bytes)? _sheet;
    private MediaComposition? _composition;
    private readonly Dictionary<int, ImageSource> _frames = [];
    private readonly Queue<int> _frameOrder = [];

    private ImageSource Remember(int key, ImageSource frame)
    {
        if (_frames.TryAdd(key, frame))
        {
            _frameOrder.Enqueue(key);
            if (_frames.Count > 24)
            {
                _frames.Remove(_frameOrder.Dequeue());
            }
        }

        return frame;
    }

    public async Task<ImageSource?> GetAsync(int second, CancellationToken token)
    {
        if (Path.IsPathRooted(source))
        {
            if (_frames.TryGetValue(second, out var cached))
            {
                return cached;
            }

            if (_composition is null)
            {
                var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(source)).AsTask(token);
                var clip = await MediaClip.CreateFromFileAsync(file).AsTask(token);
                var composition = new MediaComposition();
                composition.Clips.Add(clip);
                _composition = composition;
            }

            using var thumbnail = await _composition.GetThumbnailAsync(TimeSpan.FromSeconds(second), 160, 0, VideoFramePrecision.NearestKeyFrame).AsTask(token);
            var image = new BitmapImage();
            await image.SetSourceAsync(thumbnail);
            token.ThrowIfCancellationRequested();
            return Remember(second, image);
        }

        if (!_boardLoaded)
        {
            _board = await LoadStoryboardAsync(token);
            _boardLoaded = true;
        }

        if (_board is not { } board)
        {
            return null;
        }

        // The first index is the origin. Subsequent entries mark the start of each tile.
        var end = Array.FindLastIndex(board.Times, time => time <= second);
        var tile = Math.Max(0, end - 1);
        if (_frames.TryGetValue(tile, out var frame))
        {
            return frame;
        }

        var tilesPerSheet = checked(board.Columns * board.Rows);
        var sheetIndex = tile / tilesPerSheet;
        if (sheetIndex >= board.Sheets.Length)
        {
            return null;
        }

        if (_sheet is not { } sheet || sheet.Index != sheetIndex)
        {
            var url = board.Sheets[sheetIndex];
            var uri = GetHttpsUri(url);
            if (uri is null)
            {
                return null;
            }

            sheet = (sheetIndex, await InternalHttpExtensions.ImageClient.GetByteArrayAsync(uri, token));
            _sheet = sheet;
        }

        using var stream = new MemoryStream(sheet.Bytes).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        token.ThrowIfCancellationRequested();
        // Some storyboards report zero tile dimensions but provide the sheet grid.
        var width = board.Width > 0 ? board.Width : (int)decoder.PixelWidth / board.Columns;
        var height = board.Height > 0 ? board.Height : (int)decoder.PixelHeight / board.Rows;
        var cell = tile % tilesPerSheet;
        var transform = new BitmapTransform
        {
            Bounds = new BitmapBounds
            {
                X = (uint)(cell % board.Columns * width),
                Y = (uint)(cell / board.Columns * height),
                Width = (uint)width,
                Height = (uint)height,
            },
        };
        // WIC can still read the stream while decoding. Wait for native completion
        // before honoring cancellation and releasing the stream.
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        token.ThrowIfCancellationRequested();
        var result = new WriteableBitmap(width, height);
        using (var buffer = result.PixelBuffer.AsStream())
        {
            await buffer.WriteAsync(pixels.DetachPixelData(), token);
        }

        result.Invalidate();
        return Remember(tile, result);
    }

    private async Task<Storyboard?> LoadStoryboardAsync(CancellationToken token)
    {
        var json = await InternalHttpExtensions.ImageClient.GetStringAsync(source, token);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("code").GetInt32() != 0 || !root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("image", out var images)
            || images.ValueKind != JsonValueKind.Array || images.GetArrayLength() == 0)
        {
            return null;
        }

        int[] times;
        if (data.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Array && index.GetArrayLength() > 0)
        {
            times = index.EnumerateArray().Select(time => time.GetInt32()).ToArray();
        }
        else if (data.TryGetProperty("pvdata", out var pvdata) && GetHttpsUri(pvdata.GetString()) is { } uri)
        {
            // The external index stores timestamps as big-endian unsigned 16-bit seconds.
            var bytes = await InternalHttpExtensions.ImageClient.GetByteArrayAsync(uri, token);
            if (bytes.Length == 0 || bytes.Length % sizeof(ushort) != 0)
            {
                return null;
            }

            times = new int[bytes.Length / sizeof(ushort)];
            for (var i = 0; i < times.Length; i++)
            {
                times[i] = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i * sizeof(ushort)));
            }
        }
        else
        {
            return null;
        }

        var board = new Storyboard(times, images.EnumerateArray().Select(url => url.GetString()!).ToArray(),
            data.GetProperty("img_x_len").GetInt32(), data.GetProperty("img_y_len").GetInt32(),
            data.GetProperty("img_x_size").GetInt32(), data.GetProperty("img_y_size").GetInt32());
        return board is { Columns: > 0, Rows: > 0 } ? board : null;
    }

    private static Uri? GetHttpsUri(string? url)
    {
        var address = url?.StartsWith("//", StringComparison.Ordinal) == true ? "https:" + url : url;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }
}
