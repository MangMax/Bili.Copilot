// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal readonly record struct ListeningTint(byte R, byte G, byte B)
{
    internal static ListeningTint Neutral => new(76, 76, 80);
}

internal readonly record struct ListeningPalette(ListeningTint Top, ListeningTint Left, ListeningTint Right)
{
    internal const int Width = 32;
    internal const int Height = 20;

    internal static ListeningPalette Neutral => new(ListeningTint.Neutral, ListeningTint.Neutral, ListeningTint.Neutral);

    internal static ListeningPalette FromBgra(ReadOnlySpan<byte> pixels)
    {
        if (pixels.Length != Width * Height * 4)
        {
            return Neutral;
        }

        return new(Sample(pixels, 0, 0, Width, 9), Sample(pixels, 0, 9, 16, Height), Sample(pixels, 16, 9, Width, Height));
    }

    private static ListeningTint Sample(ReadOnlySpan<byte> pixels, int left, int top, int right, int bottom)
    {
        double red = 0, green = 0, blue = 0, total = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var i = ((y * Width) + x) * 4;
                if (pixels[i + 3] < 160)
                {
                    continue;
                }

                var r = pixels[i + 2];
                var g = pixels[i + 1];
                var b = pixels[i];
                // Prefer the artwork over letterboxing and white title lettering.
                var chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                var weight = 12 + chroma;
                red += r * weight;
                green += g * weight;
                blue += b * weight;
                total += weight;
            }
        }

        if (total == 0)
        {
            return ListeningTint.Neutral;
        }

        red /= total;
        green /= total;
        blue /= total;
        var luma = (0.2126 * red) + (0.7152 * green) + (0.0722 * blue);
        var level = Math.Clamp(luma * 0.7, 46, 108);
        byte Tone(double channel) => (byte)Math.Clamp(level + ((channel - luma) * 0.95), 12, 210);
        return new(Tone(red), Tone(green), Tone(blue));
    }
}
