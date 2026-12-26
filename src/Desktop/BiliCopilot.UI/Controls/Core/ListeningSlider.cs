// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using System.Windows.Input;
using Windows.System;

namespace BiliCopilot.UI.Controls.Core;

/// <summary>Native seek slider with song boundaries shared by the listening transports.</summary>
public sealed partial class ListeningSlider : Slider
{
    private FrameworkElement? _track;
    private FrameworkElement? _played;
    private FrameworkElement? _thumb;
    private ListeningSegment? _hovered;
    private Popup? _songTip;
    private uint? _seekingPointer;

    public ICommand? SeekCommand
    {
        get;
        set
        {
            if (field != value)
            {
                _seekingPointer = null;
                field = value;
            }
        }
    }

    public double PlaybackPosition
    {
        get;
        set
        {
            field = value;
            if (!_seekingPointer.HasValue)
            {
                Value = value;
            }
        }
    }

    public ListeningSlider()
    {
        DefaultStyleKey = typeof(Slider);
        RegisterPropertyChangedCallback(MaximumProperty, (_, _) => UpdateSegments());
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnSeekPressed), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSeekReleased), true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(OnSeekCanceled), true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnSeekCanceled), true);
        AddHandler(KeyUpEvent, new KeyEventHandler(OnSeekKeyUp), true);
        PointerEntered += OnHover;
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnHover), true);
        PointerExited += (_, _) => ShowSong(null);
        Loaded += (_, _) =>
        {
            ListeningPreferences.Current.PropertyChanged -= OnPreferenceChanged;
            ListeningPreferences.Current.PropertyChanged += OnPreferenceChanged;
            UpdateSegments();
        };
        Unloaded += (_, _) =>
        {
            _seekingPointer = null;
            ListeningPreferences.Current.PropertyChanged -= OnPreferenceChanged;
            ShowSong(null);
        };
    }

    private void OnSeekPressed(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse
            || args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _seekingPointer ??= args.Pointer.PointerId;
        }
    }

    private void OnSeekReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_seekingPointer != args.Pointer.PointerId)
        {
            return;
        }

        _seekingPointer = null;
        Value = Layout.TimeAt(args.GetCurrentPoint(this).Position.X);
        Seek();
    }

    private void OnSeekCanceled(object sender, PointerRoutedEventArgs args)
    {
        // The native track releases capture inside PointerReleased. Let that event
        // finish routing before discarding a preview that did not commit.
        var pointer = args.Pointer.PointerId;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_seekingPointer == pointer)
            {
                _seekingPointer = null;
                Value = PlaybackPosition;
            }
        });
    }

    private void OnSeekKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.Home or VirtualKey.End or VirtualKey.PageDown or VirtualKey.PageUp)
        {
            Seek();
        }
    }

    private void Seek()
    {
        if (IsEnabled && Math.Abs(PlaybackPosition - Value) >= StepFrequency / 2 && SeekCommand?.CanExecute(Value) == true)
        {
            SeekCommand.Execute(Value);
        }
    }

    private void OnPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(ListeningPreferences.Segments) or nameof(ListeningPreferences.SongHint))
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ShowSong(null);
                UpdateSegments();
            });
        }
    }

    internal ListeningProgram? Program
    {
        get;
        set
        {
            if (ReferenceEquals(field, value))
            {
                return;
            }

            field = value;
            ShowSong(null);
            UpdateSegments();
        }
    }

    private ListeningTimelineLayout Layout => new(_track?.ActualWidth ?? 0, _thumb?.ActualWidth ?? 0, Maximum);

    protected override void OnApplyTemplate()
    {
        _track?.SizeChanged -= OnTrackSizeChanged;
        _thumb?.SizeChanged -= OnTrackSizeChanged;
        base.OnApplyTemplate();
        _track = GetTemplateChild("HorizontalTrackRect") as FrameworkElement;
        _played = GetTemplateChild("HorizontalDecreaseRect") as FrameworkElement;
        _thumb = GetTemplateChild("HorizontalThumb") as FrameworkElement;
        _track?.SizeChanged += OnTrackSizeChanged;
        if (_thumb is not null)
        {
            // Use the track’s absolute coordinates for both clicks and drags, including presses on the thumb.
            _thumb.IsHitTestVisible = false;
            _thumb.SizeChanged += OnTrackSizeChanged;
        }

        UpdateSegments();
    }

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs args) => UpdateSegments();

    private void UpdateSegments()
    {
        if (_track is not { ActualHeight: > 0 } || _played is null || _thumb is null)
        {
            return;
        }

        // Both native track layers share their left edge. Clip them together so
        // moving the thumb needs no redraw and never changes the hit surface.
        var track = ElementCompositionPreview.GetElementVisual(_track);
        var played = ElementCompositionPreview.GetElementVisual(_played);
        var spans = Layout.Spans(ListeningPreferences.Current.Segments ? Program : null);
        if (spans.Count == 0)
        {
            track.Clip = played.Clip = null;
            return;
        }

        var height = (float)_track.ActualHeight;
        using var builder = new CanvasPathBuilder(null);
        foreach (var (left, width) in spans)
        {
            var radius = Math.Min(height, (float)width) / 2;
            using var span = CanvasGeometry.CreateRoundedRectangle(null, (float)left, 0, (float)width, height, radius, radius);
            builder.AddGeometry(span);
        }

        using var path = CanvasGeometry.CreatePath(builder);
        var compositor = track.Compositor;
        var geometry = compositor.CreatePathGeometry(new CompositionPath(path));
        track.Clip = compositor.CreateGeometricClip(geometry);
        played.Clip = compositor.CreateGeometricClip(geometry);
    }

    private void OnHover(object sender, PointerRoutedEventArgs args)
    {
        if (!ListeningPreferences.Current.SongHint || Program is not { Songs.Length: > 1 } program || _track is null || Maximum <= 0)
        {
            return;
        }

        var point = args.GetCurrentPoint(this).Position;
        if (point.X < 0 || point.X > ActualWidth || point.Y < 0 || point.Y > ActualHeight)
        {
            ShowSong(null);
            return;
        }

        var time = Layout.TimeAt(point.X);
        var index = program.IndexAt(time);
        ShowSong(index >= 0 ? program.Songs[index] : null);
    }

    private void ShowSong(ListeningSegment? song)
    {
        if (ReferenceEquals(song, _hovered))
        {
            return;
        }

        _hovered = song;
        if (song is null)
        {
            _songTip?.IsOpen = false;
            _songTip = null;

            return;
        }

        if (XamlRoot is not { } root)
        {
            return;
        }

        _songTip ??= new Popup
        {
            XamlRoot = root,
            IsHitTestVisible = false,
            Child = new TimelineHoverPreview(),
        };

        var preview = (TimelineHoverPreview)_songTip.Child;
        preview.MaxWidth = Math.Min(300, ActualWidth);
        preview.SetSong(ListeningNowPlaying.FormatTime(song.Start), song.Track?.Title ?? song.Query);
        preview.Measure(new Windows.Foundation.Size(preview.MaxWidth, 40));
        var origin = TransformToVisual(null).TransformPoint(default);
        var center = origin.X + (Layout.ThumbWidth / 2) + ((song.Start + song.End) / 2 / Maximum * (ActualWidth - Layout.ThumbWidth));
        var width = preview.DesiredSize.Width;
        _songTip.HorizontalOffset = Math.Clamp(center - (width / 2), 6, Math.Max(6, root.Size.Width - width - 6));
        _songTip.VerticalOffset = Math.Max(4, origin.Y + (ActualHeight / 2) - preview.DesiredSize.Height - 12);
        _songTip.IsOpen = true;
    }
}
