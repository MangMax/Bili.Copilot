// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System.Globalization;
using System.Numerics;
using Windows.System;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningLyricsView : UserControl
{
    private static ListeningPreferences Pref => ListeningPreferences.Current;
    private readonly DispatcherTimer _followTimer = new();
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
    private double _fontSize = 24;
    private long _travelStarted;
    private double _travelMs;
    private double _travelFrom;
    private int _travelAnchor;
    private bool _multiline;
    private bool _browsing;
    private bool _dragging;

    public ListeningLyricsView()
    {
        InitializeComponent();
        Roll.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        _followTimer.Tick += (_, _) => ResumeFollowing();
    }

    public event Action<double>? SeekRequested;

    internal void ApplyPreferences()
    {
        if (_browsing)
        {
            PauseFollowing();
        }

        AutomationProperties.SetName(Roll, ResourceToolkit.GetLocalizedString(
            Pref.TapSeek ? StringNames.ListeningLyricsBrowse : StringNames.ListeningLyricsTab));
        RefreshLayout();
    }

    internal bool IsMini
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                StopBrowsing();
                RefreshLayout();
            }
        }
    }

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
        MoveWordsTo(StageLine);
        _wordCount = 0;
        _lines = lines;
        _multiline = lines.Any(line => line.Text.Contains('\n'));
        _index = ListeningLyrics.FindIndex(lines, _seconds, out _next);
        Rows.ItemsSource = lines.Select(line => line.Text).ToArray();
        RefreshLayout();
    }

    public void UpdatePosition(double seconds, bool playing, double playbackRate)
    {
        if (!double.IsFinite(seconds))
        {
            return;
        }

        // A new mpv sample can lag behind the interpolated clock by a few frames.
        if (playing && seconds < _seconds && _seconds - seconds < 0.2)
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
                var boundary = _index >= 0 ? _lines[_index].End
                    : _next < _lines.Count ? _lines[_next].Start : seconds;
                var travel = animate ? ListeningPresentation.LineTravelMs(boundary - seconds, playbackRate, Pref.Travel) : 0;
                if (travel > 0)
                {
                    _scale.Duration = TimeSpan.FromMilliseconds(travel * 0.78);
                    _fade.Duration = TimeSpan.FromMilliseconds(travel * 0.58);
                }

                Emphasize(previous, travel > 0);
                Emphasize(_index, travel > 0);
                CenterCurrent(animate: false, travelMs: travel);
            }
        }
        else if (_wordCount > 0)
        {
            UpdateWords();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => RefreshLayout();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopBrowsing();
        ResetMotion();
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
        ResetMotion();
        if (IsStage)
        {
            SetVerse(animate: false);
            return;
        }

        // 使用等高行和首尾留白，首句和末句也可以居中，不必实现整份歌词的可视树。
        var multiline = _multiline && Pref.Secondary;
        var basis = ListeningPresentation.LyricRowHeight(ActualWidth, ActualHeight, multiline);
        _fontSize = IsMini ? Pref.MiniFont : Math.Clamp(basis * (multiline ? 0.36 : 0.48), 20, 44) * Pref.FontScale / 100;
        _rowHeight = IsMini ? Math.Round(Math.Clamp(ActualHeight / 3, 32, 48))
            : Math.Round(Math.Max(_fontSize * 1.35, basis * Pref.LineSpacing / 100));
        MoveWordsTo(StageLine);
        _wordCount = 0;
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
        var content = (Grid)((Viewbox)button.Content).Child;
        var label = (TextBlock)content.Children[0];
        var secondary = (TextBlock)content.Children[1];
        var split = line.Text.IndexOf('\n');
        label.Text = split < 0 ? line.Text : line.Text[..split];
        secondary.Text = split < 0 ? string.Empty : line.Text[(split + 1)..];
        LayoutLine(args.Index, button);
        button.Opacity = EdgeOpacity(args.Index);
    }

    private void OnLineClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is Button { Tag: int index, Content: Viewbox box } button)
        {
            if (ReferenceEquals(WordPanel.Parent, box.Child))
            {
                MoveWordsTo(StageLine);
                _wordCount = 0;
            }

            button.Translation = Vector3.Zero;
            _rows.Remove(index);
        }
    }

    private void LayoutLine(int index, Button button)
    {
        var box = (Viewbox)button.Content;
        var content = (Grid)box.Child;
        var label = (TextBlock)content.Children[0];
        var secondary = (TextBlock)content.Children[1];
        var compact = IsMini || Pref.Alignment == 2 || (Pref.Alignment == 0 && (ActualHeight < 280 || ActualWidth < 300));
        secondary.Visibility = Pref.Secondary && secondary.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetSeekHint(button, _lines[index]);
        button.Height = _rowHeight;
        box.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        label.TextAlignment = secondary.TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
        label.FontSize = _fontSize;
        secondary.FontSize = Math.Max(15, label.FontSize * 0.65);
        label.MaxWidth = secondary.MaxWidth = Math.Max(1, ActualWidth - 28);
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
        var content = (Grid)box.Child;
        var label = (TextBlock)content.Children[0];
        var timed = Pref.WordHighlight && !IsStage && active && _lines[index].Words.Count > 0;
        label.Visibility = timed ? Visibility.Collapsed : Visibility.Visible;
        if (timed)
        {
            MoveWordsTo(content);
            SetWords(_lines[index], label.FontSize);
        }
        else if (ReferenceEquals(WordPanel.Parent, content))
        {
            MoveWordsTo(StageLine);
            _wordCount = 0;
        }

        box.ScaleTransition = animate ? _scale : null;
        box.OpacityTransition = animate ? _fade : null;
        var scale = IsMini ? 0.81f : 0.92f;
        box.Scale = active ? Vector3.One : new Vector3(scale, scale, 1);
        box.Opacity = active ? 1 : Pref.InactiveOpacity / 100;
    }

    private void OnRowsSizeChanged()
    {
        if (_travelMs == 0)
        {
            CenterCurrent(animate: false);
        }
    }

    private void CenterCurrent(bool animate, double travelMs = 0)
    {
        if (IsStage || _browsing || _lines.Count == 0 || !IsLoaded)
        {
            return;
        }

        // Keep the previous line in place during a break. Start moving on the next cue.
        var anchor = Math.Max(0, _next - 1);
        if (_travelMs > 0 && anchor == _travelAnchor && travelMs > 0)
        {
            return;
        }

        ResetMotion();
        var target = anchor * _rowHeight;
        var delta = target - Roll.VerticalOffset;
        if (Math.Abs(delta) < 0.5 && !animate)
        {
            return;
        }

        if (travelMs <= 0 || ReduceMotion || delta <= 0 || delta > 1.5 * _rowHeight)
        {
            Roll.ChangeView(null, target, null, !animate || ReduceMotion);
            return;
        }

        _travelAnchor = anchor;
        _travelFrom = Roll.VerticalOffset;
        _travelStarted = Environment.TickCount64;
        _travelMs = travelMs;
        CompositionTarget.Rendering += OnTravelFrame;
    }

    private void OnTravelFrame(object? sender, object args)
    {
        var elapsed = (Environment.TickCount64 - _travelStarted) / _travelMs;
        var target = _travelAnchor * _rowHeight;
        if (elapsed >= 1)
        {
            ResetMotion();
            Roll.ChangeView(null, target, null, true);
            return;
        }

        // The scroll offset follows the active line. Only the small stagger between
        // adjacent lines is applied to individual rows, so scrolling can take over.
        var distance = target - _travelFrom;
        var progress = ListeningPresentation.LineTravelProgress(elapsed, 0);
        Roll.ChangeView(null, _travelFrom + (distance * progress), null, true);
        foreach (var (index, row) in _rows)
        {
            if (Math.Abs(index - _travelAnchor) * _rowHeight <= (ActualHeight / 2) + (_rowHeight * 2))
            {
                var lineProgress = ListeningPresentation.LineTravelProgress(elapsed, index - _travelAnchor);
                row.Translation = new Vector3(0, (float)(distance * (progress - lineProgress)), 0);
            }
        }
    }

    private void ResetMotion()
    {
        if (_travelMs == 0)
        {
            return;
        }

        CompositionTarget.Rendering -= OnTravelFrame;
        _travelMs = 0;
        foreach (var row in _rows.Values)
        {
            row.Translation = Vector3.Zero;
        }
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
        if (_browsing)
        {
            return 1;
        }

        return IsMini ? Math.Clamp(2 - (fromCenter / _rowHeight), 0, 1)
            : ListeningPresentation.LineOpacity(fromCenter, ActualHeight, _rowHeight);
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
        if (!_browsing)
        {
            _browsing = true;
            ResetMotion();
            UpdateEdges();
        }

        Follow.Visibility = Visibility.Visible;
        _followTimer.Stop();
        if (!_dragging && Pref.FollowDelay > 0)
        {
            _followTimer.Interval = TimeSpan.FromSeconds(Pref.FollowDelay);
            _followTimer.Start();
        }
    }

    private void StopBrowsing()
    {
        _followTimer.Stop();
        _browsing = _dragging = false;
        UpdateEdges();
        Follow.Visibility = Visibility.Collapsed;
    }

    private void OnFollowClick(object sender, RoutedEventArgs e) => ResumeFollowing();

    private void ResumeFollowing()
    {
        StopBrowsing();
        CenterCurrent(animate: true);
    }

    private static string VisibleText(string text)
    {
        var split = text.IndexOf('\n');
        return !Pref.Secondary && split >= 0 ? text[..split] : text;
    }

    private static void SetSeekHint(Button button, ListeningLine line)
    {
        var clock = ListeningNowPlaying.FormatTime(line.Start);
        var hint = string.Format(CultureInfo.CurrentCulture, ResourceToolkit.GetLocalizedString(StringNames.ListeningLyricsSeek), clock);
        AutomationProperties.SetName(button, VisibleText(line.Text));
        button.IsTabStop = Pref.TapSeek;
        button.IsHitTestVisible = Pref.TapSeek;
        AutomationProperties.SetHelpText(button, Pref.TapSeek ? hint : string.Empty);
        ToolTipService.SetToolTip(button, Pref.TapSeek ? $"{VisibleText(line.Text)}\n{hint}" : null);
    }

    private void OnLineClick(object sender, RoutedEventArgs e)
    {
        if (Pref.TapSeek && sender is Button { Tag: int index } && index >= 0 && index < _lines.Count)
        {
            StopBrowsing();
            if (index == _index)
            {
                CenterCurrent(animate: true);
            }

            SeekRequested?.Invoke(_lines[index].Start);
        }
    }

    private static VerseEntranceKind Entrance => (VerseEntranceKind)Pref.Entrance;

    internal void PreviewEntrance()
    {
        if (IsStage)
        {
            SetVerse(animate: true);
        }
    }

    private void SetVerse(bool animate)
    {
        var line = _index >= 0 ? _lines[_index] : null;
        var size = Math.Clamp(Math.Min(ActualWidth * 0.068, ActualHeight / 4), 22, 70) * Pref.StageScale / 100;
        MoveWordsTo(StageLine);
        SetWords(line, size);
        AutomationProperties.SetName(Verse, VisibleText(line?.Text ?? string.Empty));
        PlainLine.Text = _wordCount == 0 ? VisibleText(line?.Text ?? string.Empty) : string.Empty;
        PlainLine.FontSize = size;
        PlainLine.MaxWidth = Math.Max(1, ActualWidth * 1.4);
        Upcoming.Visibility = Pref.NextLine && _next < _lines.Count ? Visibility.Visible : Visibility.Collapsed;
        if (_next < _lines.Count)
        {
            Upcoming.Tag = _next;
            Upcoming.Margin = new Thickness(0, size * 0.52, 0, 0);
            NextLine.FontSize = Math.Clamp(ActualWidth * 0.026, 15, 25);
            NextLine.Text = VisibleText(_lines[_next].Text);
            SetSeekHint(Upcoming, _lines[_next]);
        }

        VerseEntrance.Stop();
        var duet = Entrance == VerseEntranceKind.Duet && !ReduceMotion;
        var fromLeft = _index % 2 == 0;
        Verse.HorizontalAlignment = duet
            ? fromLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right
            : HorizontalAlignment.Center;
        if (animate && !ReduceMotion && line is not null)
        {
            VerseFade.Duration = TimeSpan.FromMilliseconds(Entrance == VerseEntranceKind.Fade ? 540 : 260);
            VerseTranslateX.From = duet ? (fromLeft ? -1 : 1) * Math.Min(88, ActualWidth * 0.1) : 0;
            VerseTranslateY.From = Entrance == VerseEntranceKind.Rise ? size * 0.6 : 0;
            VerseScaleX.From = VerseScaleY.From = Entrance == VerseEntranceKind.Focus ? 0.82 : 1;
            VerseEntrance.Begin();
        }
    }

    // Only the active line needs word visuals. Reuse the same pool on stage and in the virtualized list.
    private void MoveWordsTo(Grid host)
    {
        if (!ReferenceEquals(WordPanel.Parent, host))
        {
            (WordPanel.Parent as Grid)?.Children.Remove(WordPanel);
            host.Children.Add(WordPanel);
        }
    }

    private void SetWords(ListeningLine? line, double size)
    {
        _wordCount = Pref.WordHighlight ? line?.Words.Count ?? 0 : 0;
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
