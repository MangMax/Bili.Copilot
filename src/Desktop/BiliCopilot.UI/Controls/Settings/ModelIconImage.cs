// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Svg;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BiliCopilot.UI.Controls.Settings;

internal static class ModelIconImage
{
    internal static async Task<string> FromFileAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var file = File.OpenRead(path);
            var length = file.Length;
            if (length is <= 0 or > ModelIcon.MaxBytes)
            {
                throw new InvalidDataException();
            }

            var data = new byte[length];
            await file.ReadExactlyAsync(data, token).ConfigureAwait(false);
            return await NormalizeAsync(data, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("无法读取图标，请选择不超过 4 MB 的有效图片。");
        }
    }

    internal static Task<string> FromUrlAsync(string url, bool website, CancellationToken token)
        => ModelIconClient.Shared.FetchAsync(url, website, NormalizeAsync, token);

    internal static async Task<ImageSource?> DecodeAsync(string? iconData)
    {
        if (ModelIcon.ReadPng(iconData) is not { } data)
        {
            return null;
        }

        try
        {
            using var stream = new MemoryStream(data).AsRandomAccessStream();
            var image = new BitmapImage();
            await image.SetSourceAsync(stream);
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> NormalizeAsync(byte[] data, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var output = new MemoryStream();
            using var destination = output.AsRandomAccessStream();
            if (data is [0x89, 80, 78, 71, ..] or [0xff, 0xd8, ..] or [0, 0, 1, 0, ..]
                || data.AsSpan().StartsWith("GIF8"u8) || data.AsSpan().StartsWith("BM"u8)
                || (data.Length >= 12 && data.AsSpan(8, 4).SequenceEqual("WEBP"u8)))
            {
                await ResizeAsync(data, destination, token).ConfigureAwait(false);
            }
            else
            {
                var xml = ModelIcon.ReadSvg(data);
                var device = CanvasDevice.GetSharedDevice();
                using var svg = CanvasSvgDocument.LoadFromXml(device, xml);
                using var target = new CanvasRenderTarget(device, ModelIcon.Edge, ModelIcon.Edge, 96);
                using (var drawing = target.CreateDrawingSession())
                {
                    drawing.Clear(default(Windows.UI.Color));
                    drawing.DrawSvg(svg, new Windows.Foundation.Size(ModelIcon.Edge, ModelIcon.Edge));
                }

                if (!target.GetPixelBytes().AsSpan().ContainsAnyExcept((byte)0))
                {
                    throw new InvalidDataException();
                }

                await target.SaveAsync(destination, CanvasBitmapFileFormat.Png);
            }

            token.ThrowIfCancellationRequested();
            return Convert.ToBase64String(output.GetBuffer(), 0, (int)output.Length);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException("图标图片无效。");
        }
    }

    private static async Task ResizeAsync(byte[] data, IRandomAccessStream output, CancellationToken token)
    {
        // Keep adapted streams alive until WIC has finished, including when the picker closes.
        using var input = new MemoryStream(data).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(input);
        var frame = await decoder.GetFrameAsync(0);
        if (data is [0, 0, 1, 0, ..])
        {
            for (uint i = 1; i < Math.Min(decoder.FrameCount, 32); i++)
            {
                token.ThrowIfCancellationRequested();
                var next = await decoder.GetFrameAsync(i);
                if (next.PixelWidth > frame.PixelWidth)
                {
                    frame = next;
                }
            }
        }

        token.ThrowIfCancellationRequested();
        var edge = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (edge is 0 or > 8192 || frame.PixelWidth * frame.PixelHeight > 16 * 1024 * 1024)
        {
            throw new InvalidDataException();
        }

        var scale = Math.Min(1, (double)ModelIcon.Edge / edge);
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(frame.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(frame.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bitmap = await frame.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        token.ThrowIfCancellationRequested();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
    }
}
