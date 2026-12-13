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
    private enum AtmosphereKind { Aurora, Night, Still }

    private AtmosphereKind _effect;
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
        Backdrop.Opacity = 0.38;
    }

    private void SetPalette(ListeningPalette palette)
    {
        _palette = palette;
        var tint = palette.Right;
        _overlayBrush.Color = Color.FromArgb(246, (byte)(tint.R / 3), (byte)(tint.G / 3), (byte)(tint.B / 3));
        PaintGlows(_nightPalette == true);
    }

    private void PaintGlows(bool night)
    {
        _nightPalette = night;
        Color Tint(ListeningTint tint) => Color.FromArgb(night ? (byte)132 : (byte)210, tint.R, tint.G, tint.B);
        TopGlow.Fill = Glow(0.61, 0.12, 0.62, 0.79, Tint(_palette.Top));
        LeftGlow.Fill = Glow(0.22, 0.53, 0.5, 0.48, Tint(_palette.Left));
        Bloom.Fill = Glow(0.8, 0.72, 0.39, 0.56, Tint(_palette.Right));
    }

    private void OnCycleStyle(object sender, RoutedEventArgs e)
    {
        _effect = _effect switch
        {
            AtmosphereKind.Aurora => AtmosphereKind.Night,
            AtmosphereKind.Night => AtmosphereKind.Still,
            _ => AtmosphereKind.Aurora,
        };
        Refresh();
    }

    private void ApplyAtmosphere(bool stage, double width, double height)
    {
        var night = stage && _effect == AtmosphereKind.Night;
        StyleLabel.Text = ResourceToolkit.GetLocalizedString(_effect switch
        {
            AtmosphereKind.Night => StringNames.ListeningNight,
            AtmosphereKind.Still => StringNames.ListeningStill,
            _ => StringNames.ListeningAurora,
        });
        Atmosphere.Opacity = stage && _effect != AtmosphereKind.Still ? 1 : 0.84;
        // Leave at least the full travel distance around the viewport, even after resizing.
        var overhangX = Math.Max(160, width * 0.18);
        var overhangY = Math.Max(96, height * 0.16);
        Atmosphere.Margin = new Thickness(-overhangX, -overhangY, -overhangX, -overhangY);
        Stars.Visibility = Visible(night);
        if (_nightPalette != night)
        {
            // Swap whole brushes. Updating a gradient stop may leave a cached composition brush unchanged.
            PaintGlows(night);
        }

        if (night)
        {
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
        Drift(TopGlow, -125, 94, 19);
        Drift(LeftGlow, 159, -50, 14);
        Drift(Bloom, -106, -90, 17);
        Drift(Stars, -30, 32, 35);
    }

    private void Drift(UIElement target, float x, float y, int seconds)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        if (!_drifting)
        {
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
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
    }
}
