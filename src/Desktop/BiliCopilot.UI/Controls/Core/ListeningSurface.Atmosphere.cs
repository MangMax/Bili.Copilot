// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.Graphics.Canvas;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Numerics;
using Windows.UI;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningSurface
{
    private static AtmosphereKind Effect => (AtmosphereKind)Pref.Backdrop;
    private (double Width, double Height)? _starSize;
    private bool _drifting;
    private ListeningPalette _palette = ListeningPalette.Neutral;
    private bool? _nightPalette;

    private void OnBackdropChanged(DependencyObject sender, DependencyProperty property)
    {
        Backdrop.Opacity = 0;
        SetPalette(ListeningPalette.Neutral);
    }

    private void OnCoverDrawn(CanvasBitmap cover)
    {
        using var sample = new CanvasRenderTarget(cover.Device, ListeningPalette.Width, ListeningPalette.Height, 96);
        using (var drawing = sample.CreateDrawingSession())
        {
            drawing.Clear(Microsoft.UI.Colors.Transparent);
            drawing.DrawImage(cover, new Rect(0, 0, ListeningPalette.Width, ListeningPalette.Height), cover.Bounds);
        }

        SetPalette(ListeningPalette.FromBgra(sample.GetPixelBytes()));
        Backdrop.Opacity = 0.56;
    }

    private void SetPalette(ListeningPalette palette)
    {
        _palette = palette;
        PaintGlows(_nightPalette == true);
    }

    private void PaintGlows(bool night)
    {
        _nightPalette = night;
        Color Tint(ListeningTint tint, double light, int warmth)
        {
            var mid = (tint.R + tint.G + tint.B) / 3d;
            byte Channel(byte value, int offset) => (byte)Math.Clamp(
                ((mid + ((value - mid) * 1.45)) * light) + offset, 8, 216);
            return Color.FromArgb(238, Channel(tint.R, warmth), Channel(tint.G, 0), Channel(tint.B, -warmth));
        }

        TopGlow.Fill = Glow(0.57, 0.26, 0.48, 0.53, Tint(_palette.Top, night ? 0.55 : 1.12, -20));
        LeftGlow.Fill = Glow(0.28, 0.54, 0.36, 0.49, Tint(_palette.Left, night ? 0.6 : 1.16, night ? -8 : 22));
        Bloom.Fill = Glow(0.79, 0.65, 0.36, 0.45, Tint(_palette.Right, night ? 0.46 : 0.84, -14));
    }

    private void ApplyAtmosphere(double width, double height)
    {
        var night = Effect == AtmosphereKind.Night;
        BackdropLabel.Text = ResourceToolkit.GetLocalizedString(Effect switch
        {
            AtmosphereKind.Night => StringNames.ListeningNight,
            AtmosphereKind.Still => StringNames.ListeningStill,
            _ => StringNames.ListeningAurora,
        });
        Atmosphere.Opacity = Effect == AtmosphereKind.Still ? 0.76 : 1;
        // Leave at least the full travel distance around the viewport, even after resizing.
        var overhangX = Math.Max(164, width * 0.17);
        var overhangY = Math.Max(110, height * 0.16);
        Atmosphere.Margin = new Thickness(-overhangX, -overhangY, -overhangX, -overhangY);
        Stars.Visibility = Visible(night);
        if (_nightPalette != night)
        {
            // Swap whole brushes. Updating a gradient stop may leave a cached composition brush unchanged.
            PaintGlows(night);
        }

        if (night && _starSize != (width, height))
        {
            _starSize = (width, height);
            var random = new Random(146);
            var brush = new SolidColorBrush(Color.FromArgb(255, 255, 248, 231));
            for (var i = 0; i < 76; i++)
            {
                if (Stars.Children.Count <= i)
                {
                    var diameter = i % 3 == 0 ? 2 : 1;
                    Stars.Children.Add(new Ellipse { Fill = brush, Width = diameter, Height = diameter, Opacity = 0.15 + (0.07 * (i % 7)) });
                }

                Canvas.SetLeft(Stars.Children[i], (width + (2 * overhangX)) * random.NextDouble());
                Canvas.SetTop(Stars.Children[i], (height + (2 * overhangY)) * random.NextDouble());
            }
        }
    }

    private static RadialGradientBrush Glow(double x, double y, double rx, double ry, Color color)
        => new()
        {
            Center = new(x, y),
            GradientOrigin = new(x, y),
            RadiusX = rx,
            RadiusY = ry,
            GradientStops =
            {
                new GradientStop { Color = color },
                new GradientStop { Offset = 1, Color = Color.FromArgb(0, color.R, color.G, color.B) },
            },
        };

    private void UpdateDrift(bool enabled)
    {
        if (enabled == _drifting)
        {
            return;
        }

        _drifting = enabled;
        Drift(TopGlow, -160, 106, 16);
        Drift(LeftGlow, 162, -94, 12);
        Drift(Bloom, -146, -108, 14);
        Drift(Stars, -30, 32, 35);
    }

    private void Drift(UIElement target, float x, float y, int seconds)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        // Freeze the current composition frame on pause and resume without a visible jump.
        if (!_drifting)
        {
            visual.TryGetAnimationController("Translation")?.Pause();
            visual.TryGetAnimationController("Opacity")?.Pause();
            return;
        }

        if (visual.TryGetAnimationController("Translation") is { } motion)
        {
            motion.Resume();
            visual.TryGetAnimationController("Opacity")?.Resume();
            return;
        }

        using var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(0, Vector3.Zero);
        animation.InsertKeyFrame(0.45f, new Vector3(x, y, 0));
        animation.InsertKeyFrame(0.76f, new Vector3(x * 0.6f, -y * 0.18f, 0));
        animation.InsertKeyFrame(1, Vector3.Zero);
        animation.Duration = TimeSpan.FromSeconds(seconds);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Translation", animation);

        using var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0, 1);
        pulse.InsertKeyFrame(0.5f, 0.48f);
        pulse.InsertKeyFrame(1, 1);
        pulse.Duration = TimeSpan.FromSeconds(seconds * 0.73);
        pulse.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", pulse);
    }
}
