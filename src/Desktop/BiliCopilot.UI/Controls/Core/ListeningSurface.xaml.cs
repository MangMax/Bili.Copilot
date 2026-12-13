// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Icons;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Richasy.MpvKernel.Player;
using System.ComponentModel;
using Windows.System;
using Windows.UI.ViewManagement;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningSurface : PlayerControlBase
{
    private readonly SolidColorBrush _inlineBrush = new(Microsoft.UI.Colors.Transparent);
    private readonly SolidColorBrush _overlayBrush = new(Windows.UI.Color.FromArgb(242, 20, 25, 36));
    private readonly object _videoTab = new();
    private readonly object[] _listeningTabs = [new(), new(), new()];
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly UISettings _settings = new();
    private PlayerViewModel? _player;
    private MpvPlayer? _source;
    private ListeningSession? _session;
    private ListeningTrack? _displayed;
    private bool _clean;
    private bool _offscreen;
    private bool _drawing;
    private bool _floating;
    private bool _closing;
    private long _sampleTime;

    public ListeningSurface()
    {
        InitializeComponent();
        Backdrop.CoverDrawn += OnCoverDrawn;
        Backdrop.RegisterPropertyChangedCallback(BlurCoverImage.SourceProperty, OnBackdropChanged);
        SelectorBarItem[] tabs =
        [
            CreateTab(_videoTab, StringNames.ListeningReturnVideo, "ListeningVideo"),
            CreateTab(_listeningTabs[(int)ListeningMode.Album], StringNames.ListeningAlbum, "ListeningAlbum"),
            CreateTab(_listeningTabs[(int)ListeningMode.Lyrics], StringNames.ListeningLyricsTab, "ListeningLyrics"),
            CreateTab(_listeningTabs[(int)ListeningMode.Stage], StringNames.ListeningStage, "ListeningStage"),
        ];
        Modes.SetItems(tabs, _listeningTabs[(int)ListeningMode.Album]);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Lyrics.SeekRequested += OnSeek;
        EffectiveViewportChanged += (_, e) =>
        {
            var hidden = e.EffectiveViewport.Width <= 0 || e.EffectiveViewport.Height <= 0;
            if (hidden != _offscreen)
            {
                _offscreen = hidden;
                UpdateClock();
            }
        };
        _clock.Tick += (_, _) => SyncLyrics();
        AddHandler(KeyDownEvent, new KeyEventHandler(OnKey), true);
    }

    public event Action? CloseRequested;

    public bool IsWorkspace { get; set; }

    private bool IsPlaying => _source is { IsPlaying: true, IsBuffering: false } && _player?.IsPlaybackLoading == false;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _settings.AnimationsEnabledChanged -= OnMotionChanged;
        _settings.AnimationsEnabledChanged += OnMotionChanged;
        Connect(ViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            _settings.AnimationsEnabledChanged -= OnMotionChanged;
            Connect(null);
        }
    }

    private void OnMotionChanged(UISettings sender, object args)
        => DispatcherQueue.TryEnqueue(Refresh);

    protected override void OnViewModelChanged(PlayerViewModel? oldValue, PlayerViewModel? newValue)
    {
        if (IsLoaded)
        {
            Connect(newValue);
        }
    }

    private void Connect(PlayerViewModel? player)
    {
        _player?.PropertyChanged -= OnPlayerChanged;
        _session?.Changed -= OnSessionChanged;
        _player = player;
        _session = player is null ? null : ListeningSession.For(player);
        _session?.RefreshMedia();
        _player?.PropertyChanged += OnPlayerChanged;
        _session?.Changed += OnSessionChanged;
        _clean = false;
        DismissPane();
        AttachSource();
        Refresh();
        if (_player?.IsListeningQueueOpen == true)
        {
            ShowDrawer(false);
        }
    }

    private void AttachSource()
    {
        _source?.PropertyChanged -= OnPlaybackChanged;
        _source = _player?.Player;
        _source?.PropertyChanged += OnPlaybackChanged;
        _sampleTime = Environment.TickCount64;
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.IsControlsVisible):
                UpdateHeader();
                break;
            case nameof(PlayerViewModel.Player):
                AttachSource();
                Refresh();
                break;
            case nameof(PlayerViewModel.Connector):
            case nameof(PlayerViewModel.Title):
            case nameof(PlayerViewModel.ListeningPartTitle):
            case nameof(PlayerViewModel.ListeningAuthor):
            case nameof(PlayerViewModel.ListeningSubtitle):
            case nameof(PlayerViewModel.IsPlaybackLoading):
                Refresh();
                break;
            case nameof(PlayerViewModel.IsListeningQueueOpen):
                if (_player?.IsListeningQueueOpen == true)
                {
                    ShowDrawer(false);
                }
                else if (PaneHost.Content is ListeningQueueView)
                {
                    DismissPane();
                }

                break;
        }
    }

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MpvPlayer.Position):
                _sampleTime = Environment.TickCount64;
                if (!_clock.IsEnabled && !_offscreen)
                {
                    SyncLyrics();
                }

                break;
            case nameof(MpvPlayer.IsPlaying):
            case nameof(MpvPlayer.IsBuffering):
            case nameof(MpvPlayer.PlaybackRate):
                _sampleTime = Environment.TickCount64;
                UpdateClock();
                break;
            case nameof(MpvPlayer.IsFullScreen):
            case nameof(MpvPlayer.IsCompactOverlay):
                Refresh();
                break;
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => Refresh();

    private void UpdateClock()
    {
        var moving = IsLoaded && !_offscreen && IsPlaying;
        var showing = _floating || _session?.Mode is ListeningMode.Stage or ListeningMode.Lyrics;
        if (moving && showing && _displayed is not null)
        {
            _clock.Start();
        }
        else
        {
            _clock.Stop();
        }

        UpdateDrift(moving && !_floating && _session?.Mode == ListeningMode.Stage && !Lyrics.ReduceMotion);
        SyncLyrics();
    }

    private void SyncLyrics()
    {
        if (_session is null || (_session.Mode == ListeningMode.Album && !_floating))
        {
            return;
        }

        var position = ListeningPresentation.LyricPosition(_source?.Position ?? 0, _source?.PlaybackRate ?? 1,
            Environment.TickCount64 - _sampleTime, IsPlaying, _session.Offset);
        if (_floating)
        {
            var lines = _displayed?.Lines;
            var i = lines is null ? -1 : ListeningLyrics.FindIndex(lines, position);
            var message = i >= 0 ? lines![i].Text : string.Empty;
            if (FloatingLine.Text != message)
            {
                FloatingLine.Text = message;
            }
        }
        else if (_displayed is not null)
        {
            Lyrics.UpdatePosition(position, IsPlaying);
        }
    }

    private void OnSeek(double seconds)
    {
        if (_player is { Player.IsPlaybackInitialized: true } player && _session is { } session)
        {
            player.SeekToTimestampCommand.Execute(Math.Max(0, seconds - session.Offset));
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // The gradients move beyond their layout slots. Keep them inside the listening surface.
        Root.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        Refresh();
    }

    private void Refresh()
    {
        if (_drawing || Root is null)
        {
            return;
        }

        _drawing = true;
        try
        {
            if (_player is null || _session is null)
            {
                Lyrics.SetLines([]);
                _displayed = null;
                UpdateClock();
                return;
            }

            _session.RefreshMedia();
            var mode = _session.Mode;
            var stage = mode == ListeningMode.Stage;
            var album = mode == ListeningMode.Album;
            var wide = Root.ActualWidth >= 960;
            Drawer.DisplayMode = wide ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
            Drawer.PaneBackground = wide ? _inlineBrush : _overlayBrush;
            Drawer.OpenPaneLength = Math.Min(360, Math.Max(0, Root.ActualWidth));
            var width = Root.ActualWidth - (wide && Drawer.IsPaneOpen ? Drawer.OpenPaneLength : 0);
            var height = Root.ActualHeight;
            _floating = !IsWorkspace && _source?.IsCompactOverlay == true;
            _clean &= stage && !_floating && _session.LyricsTrack is not null;
            var tiny = height < 345;
            var (inset, margin, side) = ListeningPresentation.Measure(width, height, IsWorkspace, album);
            var art = !stage && side > 0;
            Drawer.Margin = new Thickness(0, inset, 0, 0);
            HeaderSlot.Visibility = Visible(!_floating && !_clean);
            HeaderSlot.Height = tiny ? 40 : 58;
            UpdateHeader();
            Modes.Select(_listeningTabs[(int)mode]);
            CollapseLabel.Visibility = FloatLabel.Visibility = Visible(width >= 620);
            ExpandWindow.Visibility = Visible(IsWorkspace && width >= 620);
            FloatButton.Visibility = Visible(width >= 420);
            var full = _source?.IsFullScreen == true;
            FullScreenIcon.Glyph = full ? IconGlyph.FullScreenMinimize : IconGlyph.FullScreenMaximize;
            var tip = ResourceToolkit.GetLocalizedString(full ? StringNames.ExitFullScreen : StringNames.EnterFullScreen);
            ToolTipService.SetToolTip(FullScreen, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullScreen, tip);
            ContentArea.Visibility = Visible(!_floating);
            ContentArea.Margin = new Thickness(margin, 0, margin, 0);
            ContentArea.ColumnSpacing = art ? 34 : 0;
            Grid.SetColumn(AlbumArea, art ? 1 : 0);
            Grid.SetColumnSpan(AlbumArea, art ? 1 : 2);
            Grid.SetColumn(TextArea, art ? 1 : 0);
            Grid.SetColumnSpan(TextArea, art ? 1 : 2);
            Floating.Visibility = Visible(_floating);
            FloatingTitle.FontSize = Math.Clamp(width / 32, 14, 18);
            FloatingTitle.MaxLines = height >= 305 ? 2 : 1;
            FloatingTitle.TextWrapping = height >= 305 ? TextWrapping.Wrap : TextWrapping.NoWrap;
            FloatingCover.Width = FloatingCover.Height = Math.Clamp(height - 158, 44, 96);
            FloatingBalance.Width = width >= 500 ? FloatingCover.Width : 0;
            FloatingLine.Visibility = Visible(_floating && height >= 250 && _session.LyricsTrack is not null);
            FloatingCover.Visibility = Visible(_floating && width >= 300 && height >= 192);
            FloatingArtist.Visibility = Visible(_floating && height >= 190);
            Transport.IsFloating = _floating;
            Transport.Margin = _floating ? new Thickness(18, 0, 18, height >= 220 ? 12 : 2) : new Thickness(margin, 0, margin, height < 440 ? 2 : 16);
            Transport.Visibility = Visible(!_clean);
            Artwork.Visibility = Visible(art);
            Sleeve.Width = side * (album ? 1.19 : 1);
            Sleeve.Height = Cover.Width = Cover.Height = side;
            ArtLabel.Width = side;
            Cover.CornerRadius = new CornerRadius(album ? 8 : 15);
            Vinyl.Visibility = Visible(album);
            Vinyl.Width = Vinyl.Height = side * 0.93;
            ArtLabel.Visibility = Visible(!album);
            AlbumArea.Visibility = Visible(album);
            AlbumArea.MaxHeight = Math.Max(85, height - inset - (tiny ? 132 : 175));
            AlbumArea.RowSpacing = height < 420 ? 3 : 13;
            TitleText.FontSize = Math.Clamp(Math.Min(height / 25, width / 32), 17, 28);
            TitleText.MaxLines = height < 480 ? 1 : 2;
            ArtistText.Visibility = Visible(height >= 390);
            var track = _session.Track;
            var lyricsTrack = _session.LyricsTrack;
            var title = _session.SongQuery ?? ListeningNowPlaying.TrackLabel(_player.Title, _player.ListeningPartTitle);
            FloatingTitle.Text = StageSong.Text = ArtTitle.Text = track?.Title ?? title ?? string.Empty;
            var artist = track is not null
                ? string.Join(" · ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrWhiteSpace(s)))
                : ListeningNowPlaying.Byline(_player.Title, _player.ListeningPartTitle, _player.ListeningAuthor);
            FloatingArtist.Text = StageArtist.Text = ArtArtist.Text = artist ?? string.Empty;
            TitleText.Text = string.IsNullOrWhiteSpace(track?.Album) ? track?.Title ?? _session.SongQuery ?? _player.Title ?? string.Empty : track.Album;
            ArtistText.Text = track is null ? _player.ListeningAuthor ?? string.Empty : $"{track.Artist} · {track.Title}".Trim(' ', '·');
            StageTitle.Visibility = Visible(stage && !_clean && height > 436);
            Effects.Visibility = Visible(!album && !_clean);
            TimingButton.Visibility = Visible(lyricsTrack is not null);
            StyleButton.Visibility = Visible(stage);
            CleanButton.Visibility = Visible(stage && lyricsTrack is not null);
            CleanExit.Visibility = Visible(_clean);
            TextArea.Visibility = Visible(!album);
            TextArea.Margin = new Thickness(0, StageTitle.Visibility == Visibility.Visible ? 42 : 0, 0, _clean ? 0 : 38);
            Empty.Visibility = Visible(lyricsTrack is null);
            Lyrics.Visibility = Visible(lyricsTrack is not null);
            Lyrics.ReduceMotion = !_settings.AnimationsEnabled || (stage && _effect == AtmosphereKind.Still);
            Lyrics.IsStage = stage;
            if (!ReferenceEquals(lyricsTrack, _displayed))
            {
                _displayed = lyricsTrack;
                Lyrics.SetLines(lyricsTrack?.Lines ?? []);
            }

            ApplyAtmosphere(stage, width, height);
            UpdateClock();
        }
        finally
        {
            _drawing = false;
        }
    }

    private void UpdateHeader()
        => Header.Visibility = Visible(IsWorkspace || _source?.IsFullScreen != true || _player?.IsControlsVisible == true);

    private static Visibility Visible(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private static SelectorBarItem CreateTab(object tag, StringNames label, string id)
    {
        var item = new SelectorBarItem { Text = ResourceToolkit.GetLocalizedString(label), Tag = tag };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        return item;
    }

    private async void OnModeChanged(object? sender, EventArgs args)
    {
        if (_drawing || _session is not { } session)
        {
            return;
        }

        if (ReferenceEquals(Modes.SelectedItem, _videoTab))
        {
            Modes.Select(_listeningTabs[(int)session.Mode]);
            await WatchAsync();
        }
        else
        {
            var index = Array.IndexOf(_listeningTabs, Modes.SelectedItem);
            if (index >= 0)
            {
                session.Mode = (ListeningMode)index;
            }
        }
    }

    private void OnMatch(object sender, RoutedEventArgs e)
    {
        if (_player is not null)
        {
            _player.IsListeningQueueOpen = false;
            ShowDrawer(true);
        }
    }

    private void ShowDrawer(bool match)
    {
        if (_player is null || _floating)
        {
            return;
        }

        _closing = false;
        PaneHeading.Text = ResourceToolkit.GetLocalizedString(match ? StringNames.ListeningMatch : StringNames.ListeningQueueTitle);
        if (match)
        {
            var panel = new ListeningMatchPanel { ViewModel = _player };
            panel.Matched += OnMatched;
            PaneHost.Content = panel;
        }
        else
        {
            PaneHost.Content = new ListeningQueueView { ViewModel = _player };
        }

        Drawer.IsPaneOpen = true;
        Refresh();
    }

    private void OnMatched()
    {
        if (_session?.Mode == ListeningMode.Album)
        {
            _session.Mode = ListeningMode.Lyrics;
        }

        DismissPane();
    }

    private void DismissPane()
    {
        if (PaneHost.Content is ListeningMatchPanel panel)
        {
            panel.Matched -= OnMatched;
            panel.CancelPending();
        }

        _closing = true;
        Drawer.IsPaneOpen = false;
        PaneHost.Content = null;
        Refresh();
    }

    private void OnPaneClosed(SplitView sender, object args)
    {
        if (!_closing && !sender.IsPaneOpen)
        {
            CloseDrawer();
        }
    }

    private void OnCloseDrawer(object sender, RoutedEventArgs e) => CloseDrawer();

    private void CloseDrawer()
    {
        if (_player is not null && PaneHost.Content is ListeningQueueView)
        {
            _player.IsListeningQueueOpen = false;
        }

        DismissPane();
    }

    internal bool HasOpenDrawer => Drawer.IsPaneOpen;

    internal bool TryDismissLayer()
    {
        if (HasOpenDrawer)
        {
            CloseDrawer();
            return true;
        }

        if (!_clean)
        {
            return false;
        }

        _clean = false;
        Refresh();
        return true;
    }

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        if (IsWorkspace && args.Key == VirtualKey.Escape && TryDismissLayer())
        {
            args.Handled = true;
        }
    }

    private void OnClean(object sender, RoutedEventArgs e)
    {
        _clean = !_clean;
        Refresh();
    }

    private async Task WatchAsync()
    {
        if (_player is { IsAudioOnly: true } player && player.ToggleAudioOnlyCommand.CanExecute(null))
        {
            await player.ToggleAudioOnlyCommand.ExecuteAsync(null);
            if (!player.IsAudioOnly)
            {
                await ListeningSession.ShowPlayerAsync(player);
                if (IsWorkspace)
                {
                    CloseRequested?.Invoke();
                }
            }
        }
    }

    private async void OnCollapse(object sender, RoutedEventArgs e)
    {
        if (IsWorkspace)
        {
            CloseRequested?.Invoke();
        }
        else if (_player is not null)
        {
            await ListeningSession.CollapseAsync(_player);
        }
    }

    private async void OnFullScreen(object sender, RoutedEventArgs e)
    {
        if (_player is not { } player)
        {
            return;
        }

        if (IsWorkspace)
        {
            await ListeningSession.ShowPlayerAsync(player);
        }

        await player.ToggleFullScreenCommand.ExecuteAsync(null);
    }

    private async void OnFloat(object sender, RoutedEventArgs e)
    {
        if (_player is not null)
        {
            await ListeningSession.ShowFloatingAsync(_player);
        }
    }

    private async void OnExpandWindow(object sender, RoutedEventArgs e)
    {
        if (_player is not null)
        {
            await ListeningSession.ShowPlayerAsync(_player);
        }
    }
}
