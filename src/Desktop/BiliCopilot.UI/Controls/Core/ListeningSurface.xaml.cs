// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Icons;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Richasy.MpvKernel.Player;
using System.ComponentModel;
using Windows.System;
using Windows.UI.ViewManagement;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningSurface : PlayerControlBase
{
    private (ListeningMode Mode, bool Clean, bool Floating)? _lastView;
    private readonly object _queueTab = new();
    private readonly object _matchTab = new();
    private double _captionLeft;
    private double _captionRight;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly UISettings _settings = new();
    private PlayerViewModel? _player;
    private MpvPlayer? _source;
    private ListeningSession? _session;
    private ListeningTrack? _displayed;
    private bool _offscreen;
    private bool _drawing;
    private bool _floating;
    private ListeningMiniMode _miniMode;
    private bool _closing;
    private Control? _paneOpener;
    private long _sampleTime;

    public ListeningSurface()
    {
        InitializeComponent();
        ListeningRadioMenu.Bind(BackdropPicker, static () => Pref.Backdrop, static index => Pref.Backdrop = index);
        ListeningRadioMenu.Bind(StyleButton, static () => Pref.Entrance, index =>
        {
            Pref.Entrance = index;
            Lyrics.PreviewEntrance();
        });

        SelectorBarItem[] tabs =
        [
            CreatePaneTab(StringNames.ListeningQueueTitle, _queueTab, "ListeningQueueTab"),
            CreatePaneTab(StringNames.ListeningMatch, _matchTab, "ListeningMatchTab"),
        ];
        PaneTabs.SetItems(tabs, _queueTab);
        PaneTabs.SelectionChanged += OnPaneTabChanged;
        Backdrop.CoverDrawn += OnCoverDrawn;
        Backdrop.RegisterPropertyChangedCallback(BlurCoverImage.SourceProperty, OnBackdropChanged);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Lyrics.SeekRequested += OnSeek;
        Transport.MiniModeRequested += ToggleMiniMode;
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
        PreviewKeyDown += OnKey;
    }

    public event Action? CloseRequested;

    public bool IsWorkspace { get; set; }

    private static ListeningPreferences Pref => ListeningPreferences.Current;

    private bool IsPlaying => _source is { IsPlaying: true, IsBuffering: false } && _player?.IsPlaybackLoading == false;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _settings.AnimationsEnabledChanged -= OnMotionChanged;
        _settings.AnimationsEnabledChanged += OnMotionChanged;
        Pref.PropertyChanged -= OnPreferenceChanged;
        Pref.PropertyChanged += OnPreferenceChanged;
        ApplyPreferences();
        Connect(ViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            Pref.PropertyChanged -= OnPreferenceChanged;
            _settings.AnimationsEnabledChanged -= OnMotionChanged;
            Connect(null);
        }
    }

    private void OnPreferenceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnPreferenceChanged(sender, args));
            return;
        }

        if (!IsLoaded)
        {
            return;
        }

        switch (args.PropertyName)
        {
            case "":
                ApplyPreferences();
                UpdateMiniSize();
                (PaneHost.Content as ListeningMatchPanel)?.UpdateSelection();
                break;
            case nameof(ListeningPreferences.StartMini):
            case nameof(ListeningPreferences.MiniWidth):
            case nameof(ListeningPreferences.QueueHeight):
                if (!_floating)
                {
                    _miniMode = Pref.InitialMini;
                }

                UpdateMiniSize();
                return;
            case nameof(ListeningPreferences.Backward):
            case nameof(ListeningPreferences.Forward):
            case nameof(ListeningPreferences.SeekButtons):
                Transport.ApplyPreferences();
                return;
            case nameof(ListeningPreferences.Dimming):
                Shade.Opacity = Pref.Dimming / 100;
                return;
            case nameof(ListeningPreferences.Offset):
                SyncLyrics();
                return;
            case nameof(ListeningPreferences.Backdrop):
            case nameof(ListeningPreferences.Entrance):
            case nameof(ListeningPreferences.Drift):
            case nameof(ListeningPreferences.Motion):
                break;
            case nameof(ListeningPreferences.CaptionFallback):
                (PaneHost.Content as ListeningMatchPanel)?.UpdateSelection();
                break;
            case nameof(ListeningPreferences.FontScale):
            case nameof(ListeningPreferences.LineSpacing):
            case nameof(ListeningPreferences.Alignment):
            case nameof(ListeningPreferences.InactiveOpacity):
            case nameof(ListeningPreferences.Secondary):
            case nameof(ListeningPreferences.WordHighlight):
            case nameof(ListeningPreferences.FollowDelay):
            case nameof(ListeningPreferences.TapSeek):
            case nameof(ListeningPreferences.StageScale):
            case nameof(ListeningPreferences.MiniFont):
            case nameof(ListeningPreferences.NextLine):
                Lyrics.ApplyPreferences();
                return;
            default:
                return;
        }

        Refresh();
    }

    private void ApplyPreferences()
    {
        Lyrics.ApplyPreferences();
        Transport.ApplyPreferences();
        Shade.Opacity = Pref.Dimming / 100;
        if (!_floating)
        {
            _miniMode = Pref.InitialMini;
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
        if (!IsWorkspace && _player != player)
        {
            _player?.Window?.SetListeningLayout(null);
            MiniQueue.Content = null;
        }

        _player?.PropertyChanged -= OnPlayerChanged;
        _session?.Changed -= OnSessionChanged;
        _player = player;
        UpdateMiniSize();
        _session = player is null ? null : ListeningSession.For(player);
        _session?.RefreshMedia();
        _player?.PropertyChanged += OnPlayerChanged;
        _session?.Changed += OnSessionChanged;
        IsClean = false;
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
            case nameof(PlayerViewModel.IsListeningCollapsed) when _player?.IsListeningCollapsed == false:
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
                // Always consume the actual sample, even if the interpolation timer is throttled.
                SyncLyrics();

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
        var showing = _floating ? _miniMode == ListeningMiniMode.Lyrics
            : _session?.Mode is ListeningMode.Stage or ListeningMode.Lyrics;
        if (moving && showing && _displayed is not null)
        {
            if (!_clock.IsEnabled)
            {
                _clock.Start();
            }
        }
        else
        {
            _clock.Stop();
        }

        UpdateDrift(moving && Pref.Drift && !_floating && Effect != AtmosphereKind.Still && !Lyrics.ReduceMotion);
        SyncLyrics();
    }

    private void SyncLyrics()
    {
        if (_session is null || _displayed is null ||
            (_floating ? _miniMode != ListeningMiniMode.Lyrics : _session.Mode == ListeningMode.Album))
        {
            return;
        }

        var rate = _source?.PlaybackRate ?? 1;
        var position = ListeningPresentation.LyricPosition(_source?.Position ?? 0, rate,
            Environment.TickCount64 - _sampleTime, IsPlaying, _session.Offset + Pref.Offset - _session.LyricStart);
        Lyrics.UpdatePosition(position, IsPlaying, rate);
    }

    private void OnSeek(double seconds)
    {
        if (_player is { Player.IsPlaybackInitialized: true } player && _session is { } session)
        {
            var target = Math.Max(session.LyricStart, seconds + session.LyricStart - session.Offset - Pref.Offset);
            if (session.Track is not null && session.Segment is { } song)
            {
                target = Math.Min(target, Math.Max(song.Start, song.End - 0.01));
            }

            player.SeekToTimestampCommand.Execute(target);
        }
    }

    private void ToggleMiniMode(ListeningMiniMode mode)
    {
        _miniMode = mode == _miniMode ? ListeningMiniMode.Compact : mode;
        SettingsToolkit.WriteLocalSetting(SettingNames.ListeningLastMini, _miniMode);
        UpdateMiniSize();
        Refresh();
        if (_miniMode == ListeningMiniMode.Queue)
        {
            AnimateIn(MiniQueue, 0, 12);
        }
    }

    private void UpdateMiniSize()
    {
        if (IsWorkspace || _player?.Window is not { } window)
        {
            return;
        }

        window.SetListeningLayout(ListeningMiniLayout.Create(_miniMode, XamlRoot?.RasterizationScale ?? 1, Pref.MiniWidth, Pref.QueueHeight));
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
                Transport.SetProgram(null);
                Lyrics.SetLines([]);
                _displayed = null;
                UpdateClock();
                return;
            }

            _session.RefreshMedia();
            Transport.SetProgram(_session.Program);
            var mode = _session.Mode;
            var stage = mode == ListeningMode.Stage;
            var album = mode == ListeningMode.Album;
            var width = Root.ActualWidth;
            Drawer.OpenPaneLength = Math.Min(384, width);
            var height = Root.ActualHeight;
            var wasFloating = _floating;
            _floating = !IsWorkspace && _source?.IsCompactOverlay == true;
            if (wasFloating && !_floating)
            {
                _miniMode = Pref.InitialMini;
                UpdateMiniSize();
            }

            IsClean &= !album && !_floating && _session.LyricsTrack is not null;
            var tiny = height < 345;
            var layout = ListeningPresentation.Measure(width, height, IsWorkspace, album);
            var (inset, margin, side) = layout;
            var dock = !_floating && !IsClean && !stage && layout.CanDock(width, height);
            var stacked = album && !_floating && side == 0 && width >= 310 && height - inset >= 490;
            if (stacked)
            {
                side = Math.Min(330, Math.Min((width - (margin * 2)) / 1.19, height - inset - 330));
            }

            var art = !stage && !IsClean && !_floating && side > 0;
            var split = art && !stacked;
            var compactTitle = !IsClean && !album && !art && height - inset >= 360;
            UpdateHeaderLayout();
            UpdateHeader();
            Modes.SelectedItem = Modes.Items[(int)mode];
            var full = _source?.IsFullScreen == true;
            FullScreenIcon.Glyph = ScreenOptionIcon.Glyph = full ? IconGlyph.FullScreenMinimize : IconGlyph.FullScreenMaximize;
            var tip = ResourceToolkit.GetLocalizedString(full ? StringNames.ExitFullScreen : StringNames.EnterFullScreen);
            ScreenOption.Text = tip;
            ToolTipService.SetToolTip(FullScreen, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FullScreen, tip);
            // One transport stays bound during resizing, drawer transitions and mode switches.
            ContentArea.Margin = _floating ? new Thickness(0) : new Thickness(margin, 0, margin, 0);
            ContentArea.ColumnSpacing = split ? 34 : 0;
            TopSpace.Height = BottomSpace.Height = dock || stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            MainRow.Height = dock || stacked ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
            Grid.SetRow(Artwork, album && dock ? 0 : 1);
            Grid.SetRowSpan(Artwork, album && dock ? 4 : 1);
            Grid.SetColumnSpan(Artwork, stacked ? 2 : 1);
            Artwork.VerticalAlignment = stacked ? VerticalAlignment.Top : VerticalAlignment.Center;
            Grid.SetColumn(AlbumArea, split ? 1 : 0);
            Grid.SetColumnSpan(AlbumArea, split ? 1 : 2);
            var sleeveWidth = side * (album ? 1.19 : 1);
            var labelWidth = dock ? Math.Max(330, side) : Math.Max(side, Math.Clamp((width / 2) - margin - 18, 0, 290));
            AlbumArea.MaxWidth = stacked ? sleeveWidth : dock ? 540 : 620;
            // Keep cover and metadata in one auto-sized row, centered together with the transport.
            AlbumArea.Margin = stacked ? new Thickness(0, side + 14, 0, 0) : new Thickness(0);
            Grid.SetColumn(TextArea, split ? 1 : 0);
            Grid.SetColumnSpan(TextArea, split ? 1 : 2);
            Grid.SetRow(TextArea, dock ? 0 : 1);
            Grid.SetRowSpan(TextArea, dock ? 4 : 1);
            Grid.SetColumn(Transport, dock && album ? 1 : 0);
            Grid.SetColumnSpan(Transport, dock ? 1 : 2);
            Transport.MaxWidth = stacked ? Math.Max(330, sleeveWidth) : dock ? album ? 540 : labelWidth : 1040;
            Floating.Visibility = Visible(_floating);
            var miniLyrics = _floating && _miniMode == ListeningMiniMode.Lyrics;
            var showQueue = _floating && _miniMode == ListeningMiniMode.Queue;
            MiniQueue.Visibility = Visible(showQueue);
            if (showQueue)
            {
                MiniQueue.Content ??= new ListeningQueueView { ViewModel = _player };
            }
            else
            {
                MiniQueue.Content = null;
            }

            if (_floating)
            {
                TopSpace.Height = GridLength.Auto;
            }

            Grid.SetRow(Transport, _floating ? 0 : 2);
            Transport.IsFloating = _floating;
            Transport.SetMiniMode(_miniMode);
            Transport.Margin = _floating ? new Thickness(12, 0, 12, 6)
                : dock ? new Thickness(0, album ? 20 : 8, 0, 0)
                : new Thickness(0, 0, 0, height < 440 ? 2 : 16);
            Transport.Visibility = Visible(!IsClean);
            Artwork.Visibility = Visible(art);
            Sleeve.Width = sleeveWidth;
            Sleeve.Height = Cover.Width = Cover.Height = side;
            ArtLabel.Width = labelWidth;
            ArtTitle.TextAlignment = ArtArtist.TextAlignment = dock ? TextAlignment.Left : TextAlignment.Center;
            ArtLabel.Padding = dock && _session.LyricsTrack is not null ? new Thickness(0, 0, 88, 0) : new Thickness(0);
            Cover.CornerRadius = new CornerRadius(Math.Clamp(side / 24, 8, 20));
            Vinyl.Visibility = Visible(album);
            Vinyl.Width = Vinyl.Height = side * 0.93;
            ArtLabel.Visibility = Visible(!album);
            AlbumArea.Visibility = Visible(album && !_floating);
            AlbumArea.MaxHeight = Math.Max(85, height - inset - (tiny ? 132 : 175));
            AlbumArea.RowSpacing = height < 420 ? 3 : 13;
            TitleText.FontSize = Math.Clamp(Math.Min(height / 21, width / 31), 18, 36);
            TitleText.MaxLines = height < 480 || stacked ? 1 : 2;
            ArtistText.Visibility = Visible(height >= 390);
            var track = _session.Track;
            var lyricsTrack = _session.LyricsTrack;
            var title = _session.SongQuery ?? ListeningNowPlaying.TrackLabel(_player.Title, _player.ListeningPartTitle);
            FloatingTitle.Text = StageSong.Text = ArtTitle.Text = track?.Title ?? title ?? string.Empty;
            var artist = track is not null
                ? string.Join(" · ", new[] { track.Artist, track.Album }.Where(s => !string.IsNullOrWhiteSpace(s)))
                : ListeningNowPlaying.Byline(_player.Title, _player.ListeningPartTitle, _player.ListeningAuthor);
            FloatingArtist.Text = StageArtist.Text = ArtArtist.Text = artist ?? string.Empty;
            TitleText.Text = ArtTitle.Text;
            ArtistText.Text = ArtArtist.Text;
            StageTitle.Visibility = Visible(compactTitle && !_floating);
            StageTitle.Margin = new Thickness(0, 0, stage ? 204 : 90, 0);
            Effects.Visibility = Visible(!album && !IsClean && !_floating);
            Grid.SetColumnSpan(Effects, dock ? 1 : 2);
            Effects.HorizontalAlignment = dock ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            Effects.VerticalAlignment = dock ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            Effects.Width = dock ? labelWidth : double.NaN;
            Effects.Padding = dock ? new Thickness(0, 0, 0, 4) : new Thickness(0);
            TimingButton.Visibility = Visible(lyricsTrack is not null);
            StyleButton.Visibility = Visible(stage);
            StyleLabel.Text = ResourceToolkit.GetLocalizedString((VerseEntranceKind)Pref.Entrance switch
            {
                VerseEntranceKind.Duet => StringNames.ListeningDuet,
                VerseEntranceKind.Focus => StringNames.ListeningFocus,
                VerseEntranceKind.Fade => StringNames.ListeningFade,
                _ => StringNames.ListeningRise,
            });
            CleanButton.Visibility = Visible(lyricsTrack is not null);
            CleanExit.Visibility = Visible(IsClean);
            MiniEmpty.Visibility = Visible(miniLyrics && lyricsTrack is null);
            TextArea.Visibility = Visible(_floating ? miniLyrics && lyricsTrack is not null : !album);
            TextArea.Margin = miniLyrics ? new Thickness(4, 0, 4, 4)
                : new Thickness(0, compactTitle ? 50 : !dock && !IsClean && (stage || lyricsTrack is not null) ? 36 : 0, 0, 0);
            TextArea.MaxWidth = IsClean && !stage ? 840 : double.PositiveInfinity;
            Empty.Visibility = Visible(lyricsTrack is null);
            if (lyricsTrack is null)
            {
                var status = _session.MatchStatus;
                var pending = status is StringNames.ListeningIdentifying or StringNames.ListeningFinding or StringNames.ListeningRanking;
                var message = _session.Program is null ? StringNames.ListeningNoLyrics
                    : _session.Segment is null ? StringNames.ListeningBetweenSongs : StringNames.ListeningSongNoLyrics;
                MiniEmpty.Text = EmptyHeading.Text = ResourceToolkit.GetLocalizedString(pending ? status.GetValueOrDefault() : message)
                    + (pending && _session.ProgressText is { } progress ? $"  {progress}" : string.Empty);
                EmptyHint.Text = status is null && _session.Program is { } program
                    ? ListeningSession.MatchCountLabel(program)
                    : ResourceToolkit.GetLocalizedString(status ?? StringNames.ListeningMatchSource);
                EmptyHint.Visibility = Visible(height - inset > 350 && !pending);
            }

            Lyrics.Visibility = Visible(lyricsTrack is not null);
            Lyrics.ReduceMotion = !Pref.Motion || !_settings.AnimationsEnabled;
            Lyrics.IsMini = miniLyrics;
            Lyrics.IsStage = stage && !_floating;
            if (!ReferenceEquals(lyricsTrack, _displayed))
            {
                _displayed = lyricsTrack;
                Lyrics.SetLines(lyricsTrack?.Lines ?? []);
            }

            ApplyAtmosphere(Root.ActualWidth, height);
            UpdateClock();
            var view = (mode, IsClean, _floating);
            if (_lastView != view)
            {
                var direction = Math.Sign((int)mode - (int)(_lastView?.Mode ?? mode));
                AnimateIn(Deck, direction * 36, direction == 0 ? 14 : 0);
            }

            _lastView = view;
        }
        finally
        {
            _drawing = false;
        }
    }

    internal bool ShowsHeader => Header.Visibility == Visibility.Visible;
    internal FrameworkElement NavigationRegion => Navigation;
    internal FrameworkElement ModeRegion => Modes;
    internal FrameworkElement ToolsRegion => WindowTools;

    internal void SetCaptionInsets(double left, double right)
    {
        if (_captionLeft != left || _captionRight != right)
        {
            _captionLeft = left;
            _captionRight = right;
            UpdateHeaderLayout();
        }
    }

    private void UpdateHeaderLayout()
    {
        var chrome = ListeningPresentation.Header(Root.ActualWidth, _captionLeft, _captionRight);
        Header.Margin = new Thickness(chrome.Left, chrome.Top, chrome.Right, 0);
        WindowTools.Margin = new Thickness(0, 0, chrome.ToolsInset, 0);
        Drawer.Margin = new Thickness(0, _floating || IsClean ? IsWorkspace ? 0 : 46 : chrome.Top + Header.Height, 0, 0);
        VideoLabel.Visibility = BackdropLabel.Visibility = Visible(chrome.Labels);
        ExpandWindow.Visibility = Visible(IsWorkspace && chrome.Labels);
        FloatButton.Visibility = FullScreen.Visibility = Visible(chrome.WindowButtons);
        foreach (var tab in Modes.Items)
        {
            tab.Padding = new Thickness(chrome.Labels ? 20 : 10, 6, chrome.Labels ? 20 : 10, 6);
            tab.FontSize = chrome.Labels ? 16 : 14;
        }
    }

    private void UpdateHeader()
        => Header.Visibility = Visible(!_floating && !IsClean && (IsWorkspace || _source?.IsFullScreen != true || _player?.IsControlsVisible == true));

    private static Visibility Visible(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private void OnModeChanged()
    {
        if (!_drawing && _session is { } session && Modes.SelectedItem is { } selected)
        {
            session.Mode = (ListeningMode)Modes.Items.IndexOf(selected);
        }
    }

    private void OnOptionsOpening()
    {
        var full = _source?.IsFullScreen == true;
        FloatOption.Visibility = Visible(FloatButton.Visibility == Visibility.Collapsed);
        ScreenOption.Visibility = Visible(FullScreen.Visibility == Visibility.Collapsed);
        ExpandOption.Visibility = Visible(IsWorkspace && ExpandWindow.Visibility == Visibility.Collapsed);
        PinOption.Visibility = Visible(!IsWorkspace && !full);
        PinOption.IsChecked = ViewModel.IsTopMost;
        ReloadOption.Visibility = Visible(ViewModel.IsPlaybackRefreshAvailable);
        BackOption.Visibility = Visible(ViewModel.UseIntegrationOperation);
        CloseOption.Visibility = Visible(!IsWorkspace && full);
    }

    private void OnCloseWindow() => ViewModel.CloseOrCollapse();

    private static SelectorBarItem CreatePaneTab(StringNames label, object tag, string id)
    {
        var item = new SelectorBarItem { Text = ResourceToolkit.GetLocalizedString(label), Tag = tag };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, id);
        return item;
    }

    private void OnPaneTabChanged(object? sender, EventArgs args)
    {
        if (_player is null || !Drawer.IsPaneOpen)
        {
            return;
        }

        if (ReferenceEquals(PaneTabs.SelectedItem, _matchTab))
        {
            ShowDrawer(true);
        }
        else
        {
            _player.IsListeningQueueOpen = true;
        }
    }

    private void OnMatch() => ShowDrawer(true);

    private void ShowDrawer(bool match)
    {
        if (_player is null || _floating)
        {
            return;
        }

        var switching = Drawer.IsPaneOpen;
        if (!switching && XamlRoot is { } root)
        {
            _paneOpener = FocusManager.GetFocusedElement(root) as Control;
        }

        _closing = false;
        PaneTabs.Select(match ? _matchTab : _queueTab);
        DetachMatchPanel();
        if (match)
        {
            var panel = new ListeningMatchPanel { ViewModel = _player };
            panel.Matched += OnMatched;
            PaneHost.Content = panel;
            _player.IsListeningQueueOpen = false;
        }
        else
        {
            PaneHost.Content = new ListeningQueueView { ViewModel = _player };
        }

        if (switching)
        {
            AnimateIn(PaneHost, match ? 16 : -16, 0);
            return;
        }

        Drawer.IsPaneOpen = true;
        AnimateIn(PaneBody, 0, 12);
        Refresh();
        ClosePaneButton.Focus(FocusState.Programmatic);
    }

    private void AnimateIn(UIElement target, float x, float y)
    {
        if (!Pref.Motion || !_settings.AnimationsEnabled || !IsLoaded || _offscreen)
        {
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(target, true);
        var visual = ElementCompositionPreview.GetElementVisual(target);
        var compositor = visual.Compositor;
        using var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 0.85f), new Vector2(0.24f, 1));
        using var motion = compositor.CreateVector3KeyFrameAnimation();
        motion.InsertKeyFrame(0, new Vector3(x, y, 0));
        motion.InsertKeyFrame(1, Vector3.Zero, easing);
        motion.Duration = TimeSpan.FromMilliseconds(420);
        visual.StartAnimation("Translation", motion);
        using var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0.08f);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(260);
        visual.StartAnimation("Opacity", fade);
    }

    private void OnMatched()
    {
        if (Pref.SwitchAfterMatch && _session?.Mode == ListeningMode.Album)
        {
            _session.Mode = ListeningMode.Lyrics;
        }

        DismissPane();
    }

    private void DetachMatchPanel()
    {
        if (PaneHost.Content is ListeningMatchPanel panel)
        {
            panel.Matched -= OnMatched;
            panel.CancelPending();
        }
    }

    private void DismissPane()
    {
        DetachMatchPanel();
        _closing = true;
        if (!Drawer.IsPaneOpen || !IsLoaded)
        {
            PaneHost.Content = null;
        }

        Drawer.IsPaneOpen = false;
        Refresh();
        if (_player is not null && _paneOpener is { IsLoaded: true, IsEnabled: true } opener)
        {
            opener.Focus(FocusState.Programmatic);
        }

        _paneOpener = null;
    }

    private void OnPaneClosed(SplitView sender, object args)
    {
        if (sender.IsPaneOpen)
        {
            return;
        }

        if (!_closing)
        {
            CloseDrawer();
        }

        PaneHost.Content = null;
    }

    private void OnCloseDrawer(object sender, RoutedEventArgs e) => CloseDrawer();

    private void CloseDrawer()
    {
        if (_player is { IsListeningQueueOpen: true } && PaneHost.Content is ListeningQueueView)
        {
            _player.IsListeningQueueOpen = false;
            return;
        }

        DismissPane();
    }

    internal bool HasOpenDrawer => Drawer.IsPaneOpen;

    internal bool IsClean { get; private set; }

    internal bool TryDismissLayer()
    {
        if (_floating && _miniMode != ListeningMiniMode.Compact)
        {
            ToggleMiniMode(_miniMode);
            Transport.FocusPlayback();
            return true;
        }

        if (HasOpenDrawer)
        {
            CloseDrawer();
            return true;
        }

        if (!IsClean)
        {
            return false;
        }

        IsClean = false;
        Refresh();
        CleanButton.Focus(FocusState.Programmatic);
        return true;
    }

    private void OnKey(object sender, KeyRoutedEventArgs args)
    {
        // XAML focus can consume Escape before the player receives the island's key-up.
        if (args.Handled || args.Key != VirtualKey.Escape || args.KeyStatus.WasKeyDown || XamlRoot is not { } root
            || VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.IsOpen && popup.IsLightDismissEnabled))
        {
            return;
        }

        if (TryDismissLayer())
        {
            args.Handled = true;
        }
        else if (!IsWorkspace && _source?.IsFullScreen == true && _player is { } player)
        {
            args.Handled = true;
            player.BackToDefaultModeCommand.Execute(null);
        }
    }

    private void OnClean(object sender, RoutedEventArgs e)
    {
        if (IsClean)
        {
            TryDismissLayer();
            return;
        }

        IsClean = true;
        Refresh();
        CleanExit.Focus(FocusState.Programmatic);
    }

    private async void OnWatch()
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

        if (!IsWorkspace && _source?.IsFullScreen == false)
        {
            // The header that owns the full-screen button hides when the pointer moves away.
            Transport.FocusPlayback();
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
