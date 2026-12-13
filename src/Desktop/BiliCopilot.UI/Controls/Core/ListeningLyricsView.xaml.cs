// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System.Globalization;
using System.Numerics;
using Windows.System;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningLyricsView : UserControl
{
    private readonly DispatcherTimer _followTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly Vector3Transition _scale = new() { Duration = TimeSpan.FromMilliseconds(390) };
    private readonly ScalarTransition _fade = new() { Duration = TimeSpan.FromMilliseconds(300) };
    private readonly Dictionary<int, Button> _rows = [];
    private readonly List<WordVisual> _words = [];
    private IReadOnlyList<ListeningLine> _lines = [];
    private int _index = -1;
    private int _next;
    private int _wordCount;
    private double _seconds;
    private double _rowHeight = 56;
    private bool _browsing;
    private bool _dragging;

    public ListeningLyricsView()
    {
        InitializeComponent();
        Roll.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        _followTimer.Tick += (_, _) => ResumeFollowing();
    }

    public event Action<double>? SeekRequested;

    public bool IsStage
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            StopBrowsing();
            Roll.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Stage.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            RefreshLayout();
        }
    }

    public bool ReduceMotion
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                RefreshLayout();
            }
        }
    }

    public void SetLines(IReadOnlyList<ListeningLine> lines)
    {
        if (ReferenceEquals(_lines, lines))
        {
            return;
        }

        StopBrowsing();
        _lines = lines;
        _index = ListeningLyrics.FindIndex(lines, _seconds, out _next);
        Rows.ItemsSource = lines.Select(line => line.Text).ToArray();
        RefreshLayout();
    }

    public void UpdatePosition(double seconds, bool playing)
    {
        if (!double.IsFinite(seconds))
        {
            return;
        }

        var animate = playing && !ReduceMotion && Math.Abs(seconds - _seconds) < 1.5;
        _seconds = seconds;
        var previous = _index;
        var previousNext = _next;
        _index = ListeningLyrics.FindIndex(_lines, seconds, out _next);
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        if (_index != previous || _next != previousNext)
        {
            if (IsStage)
            {
                SetVerse(animate);
            }
            else
            {
                Emphasize(previous, animate);
                Emphasize(_index, animate);
                CenterCurrent(animate);
            }
        }
        else if (IsStage)
        {
            UpdateWords();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => RefreshLayout();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopBrowsing();
        VerseEntrance.Stop();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => RefreshLayout();

    private void RefreshLayout()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        VerseEntrance.Stop();
        if (IsStage)
        {
            SetVerse(animate: false);
            return;
        }

        // 使用等高行和首尾留白，首句和末句也可以居中，不必实现整份歌词的可视树。
        _rowHeight = Math.Round(Math.Clamp(Math.Min(ActualHeight / 7, ActualWidth * 0.155), 42, 70));
        var padding = Math.Max(0, (ActualHeight - _rowHeight) / 2);
        Rows.Margin = new Thickness(0, padding, 0, padding);
        foreach (var (index, button) in _rows)
        {
            LayoutLine(index, button);
        }

        CenterCurrent(animate: false);
        UpdateEdges();
    }

    private void OnLinePrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        var button = (Button)args.Element;
        var line = _lines[args.Index];
        _rows[args.Index] = button;
        button.Tag = args.Index;
        ((TextBlock)((Viewbox)button.Content).Child).Text = line.Text;
        SetSeekHint(button, line);
        LayoutLine(args.Index, button);
        button.Opacity = EdgeOpacity(args.Index);
    }

    private void OnLineClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is Button { Tag: int index })
        {
            _rows.Remove(index);
        }
    }

    private void LayoutLine(int index, Button button)
    {
        var box = (Viewbox)button.Content;
        var label = (TextBlock)box.Child;
        var compact = ActualHeight < 280 || ActualWidth < 300;
        button.Height = _rowHeight;
        box.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        label.TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
        label.FontSize = Math.Clamp(_rowHeight * 0.52, 18, 34);
        label.MaxWidth = Math.Max(1, ActualWidth * 1.25);
        CenterScale(box);
        Emphasize(index, animate: false);
    }

    private void OnLineSizeChanged(object sender, SizeChangedEventArgs e) => CenterScale((Viewbox)sender);

    private static void CenterScale(Viewbox box)
        => box.CenterPoint = new Vector3(box.HorizontalAlignment == HorizontalAlignment.Center ? (float)box.ActualWidth / 2 : 0,
            (float)box.ActualHeight / 2, 0);

    private void Emphasize(int index, bool animate)
    {
        if (!_rows.TryGetValue(index, out var button))
        {
            return;
        }

        var active = index == _index;
        var box = (Viewbox)button.Content;
        var label = (TextBlock)box.Child;
        box.ScaleTransition = animate ? _scale : null;
        box.OpacityTransition = animate ? _fade : null;
        box.Scale = active ? Vector3.One : new Vector3(0.815f, 0.815f, 1);
        box.Opacity = active ? 1 : 0.64;
        var color = (SolidColorBrush)Resources[active ? "LyricHighlight" : "LyricBody"];
        if (!animate || label.Foreground is not SolidColorBrush previous)
        {
            label.Foreground = color;
            return;
        }

        // 每行独立过渡，避免改动其他歌词和舞台共用的画刷。
        var brush = new SolidColorBrush(color.Color);
        label.Foreground = brush;
        var tint = new ColorAnimation
        {
            From = previous.Color,
            To = color.Color,
            Duration = _fade.Duration,
            FillBehavior = FillBehavior.Stop,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(tint, brush);
        Storyboard.SetTargetProperty(tint, nameof(SolidColorBrush.Color));
        new Storyboard { Children = { tint } }.Begin();
    }

    private void OnRowsSizeChanged(object sender, SizeChangedEventArgs e) => CenterCurrent(animate: false);

    private void CenterCurrent(bool animate)
    {
        if (IsStage || _browsing || _lines.Count == 0 || !IsLoaded)
        {
            return;
        }

        var anchor = _index >= 0 ? _index : Math.Min(_next, _lines.Count - 1);
        Roll.ChangeView(null, anchor * _rowHeight, null, !animate || ReduceMotion);
    }

    private void OnViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdateEdges();
        if (_browsing && !_dragging)
        {
            PauseFollowing();
        }
    }

    private void UpdateEdges()
    {
        foreach (var (index, button) in _rows)
        {
            button.Opacity = EdgeOpacity(index);
        }
    }

    private double EdgeOpacity(int index)
    {
        var fromCenter = Math.Abs((index * _rowHeight) - Roll.VerticalOffset);
        return Math.Clamp(((ActualHeight / 2) - fromCenter) / _rowHeight, 0.18, 1);
    }

    private void OnWheel(object sender, PointerRoutedEventArgs args) => PauseFollowing();

    private void OnRollKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Home or VirtualKey.End or VirtualKey.Tab)
        {
            PauseFollowing();
        }
    }

    private void OnDragStarted(object sender, object args)
    {
        _dragging = true;
        PauseFollowing();
    }

    private void OnDragCompleted(object sender, object args)
    {
        _dragging = false;
        if (_browsing)
        {
            PauseFollowing();
        }
    }

    private void PauseFollowing()
    {
        _browsing = true;
        Follow.Visibility = Visibility.Visible;
        _followTimer.Stop();
        if (!_dragging)
        {
            _followTimer.Start();
        }
    }

    private void StopBrowsing()
    {
        _followTimer.Stop();
        _browsing = _dragging = false;
        Follow.Visibility = Visibility.Collapsed;
    }

    private void OnFollowClick(object sender, RoutedEventArgs e) => ResumeFollowing();

    private void ResumeFollowing()
    {
        StopBrowsing();
        CenterCurrent(animate: true);
    }

    private static void SetSeekHint(Button button, ListeningLine line)
    {
        var clock = ListeningNowPlaying.FormatTime(line.Start);
        var hint = string.Format(CultureInfo.CurrentCulture, ResourceToolkit.GetLocalizedString(StringNames.ListeningLyricsSeek), clock);
        AutomationProperties.SetName(button, line.Text);
        AutomationProperties.SetHelpText(button, hint);
        ToolTipService.SetToolTip(button, $"{line.Text}\n{hint}");
    }

    private void OnLineClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int index } && index >= 0 && index < _lines.Count)
        {
            StopBrowsing();
            if (index == _index)
            {
                CenterCurrent(animate: true);
            }

            SeekRequested?.Invoke(_lines[index].Start);
        }
    }

    private void SetVerse(bool animate)
    {
        var line = _index >= 0 ? _lines[_index] : null;
        var size = Math.Clamp(Math.Min(ActualWidth * 0.068, ActualHeight / 4), 22, 70);
        _wordCount = line?.Words.Count ?? 0;
        AutomationProperties.SetName(Verse, line?.Text ?? string.Empty);
        PlainLine.Text = _wordCount == 0 ? line?.Text ?? string.Empty : string.Empty;
        PlainLine.FontSize = size;
        PlainLine.MaxWidth = Math.Max(1, ActualWidth * 1.4);
        while (_words.Count < _wordCount)
        {
            var panel = (Grid)((DataTemplate)Resources["TimedWord"]).LoadContent();
            _words.Add(new WordVisual(panel));
            WordPanel.Children.Add(panel);
        }

        for (var i = 0; i < _words.Count; i++)
        {
            _words[i].SetWord(i < _wordCount ? line!.Words[i] : null, size);
        }

        UpdateWords();
        Upcoming.Visibility = _next < _lines.Count ? Visibility.Visible : Visibility.Collapsed;
        if (_next < _lines.Count)
        {
            Upcoming.Tag = _next;
            Upcoming.Margin = new Thickness(0, size * 0.52, 0, 0);
            NextLine.FontSize = Math.Clamp(ActualWidth * 0.026, 15, 25);
            NextLine.Text = _lines[_next].Text;
            SetSeekHint(Upcoming, _lines[_next]);
        }

        VerseEntrance.Stop();
        if (animate && line is not null)
        {
            VerseEntrance.Begin();
        }
    }

    private void UpdateWords()
    {
        for (var i = 0; i < _wordCount; i++)
        {
            _words[i].Update(_seconds, ReduceMotion);
        }
    }

    // 只在有逐词时间轴时创建双层文字，之后反复使用，逐帧只更新正在演唱的词。
    private sealed class WordVisual
    {
        private readonly Grid _panel;
        private readonly TextBlock _dim;
        private readonly TextBlock _lit;
        private ListeningWord? _word;
        private double _progress;

        public WordVisual(Grid panel)
        {
            _panel = panel;
            _dim = (TextBlock)panel.Children[0];
            _lit = (TextBlock)panel.Children[1];
            _panel.SizeChanged += (_, _) => ApplyProgress();
        }

        public void SetWord(ListeningWord? word, double size)
        {
            _word = word;
            _panel.Visibility = word is null ? Visibility.Collapsed : Visibility.Visible;
            if (word is not null)
            {
                _dim.Text = _lit.Text = word.Text;
                _dim.FontSize = _lit.FontSize = size;
                _progress = -1;
            }
        }

        public void Update(double seconds, bool reduceMotion)
        {
            if (_word is null)
            {
                return;
            }

            var progress = seconds < _word.Start ? 0 : reduceMotion || seconds >= _word.End ? 1
                : (seconds - _word.Start) / (_word.End - _word.Start);
            if (progress != _progress)
            {
                _progress = progress;
                ApplyProgress();
            }
        }

        private void ApplyProgress()
        {
            if (_progress < 0)
            {
                return;
            }

            var width = _panel.ActualWidth;
            var height = _panel.ActualHeight;
            ((RectangleGeometry)_lit.Clip).Rect = new Rect(0, 0, width * _progress, height);
            var lift = (float)Math.Sin(Math.PI * _progress);
            var scale = 1 + (lift * 0.065f);
            _panel.CenterPoint = new Vector3((float)width / 2, (float)height / 2, 0);
            _panel.Translation = new Vector3(0, -lift * (float)_lit.FontSize * 0.09f, 0);
            _panel.Scale = new Vector3(scale, scale, 1);
        }
    }
}
