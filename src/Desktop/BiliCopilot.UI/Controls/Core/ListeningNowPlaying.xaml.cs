// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using System.Globalization;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningNowPlaying : PlayerControlBase
{
    private bool _scrubbing;

    public ListeningNowPlaying()
    {
        InitializeComponent();
        BackwardLabel.Text = $"−{SettingsToolkit.ReadLocalSetting(SettingNames.StepBackwardSecond, 10d):0.##}s";
        ForwardLabel.Text = $"+{SettingsToolkit.ReadLocalSetting(SettingNames.StepForwardSecond, 10d):0.##}s";
        Timeline.AddHandler(PointerPressedEvent, new PointerEventHandler(OnSeekPressed), true);
        Timeline.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnSeekCanceled), true);
        Timeline.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnSeekCanceled), true);
        Timeline.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSeekReleased), true);
        Timeline.AddHandler(KeyUpEvent, new KeyEventHandler(OnSeekKeyUp), true);
    }

    public bool IsFloating
    {
        get;
        set
        {
            field = value;
            UpdateLayoutForWidth(ActualWidth);
        }
    }

    internal static string PlayLabel(bool playing)
        => ResourceToolkit.GetLocalizedString(playing ? StringNames.Pause : StringNames.Play);

    internal static string? TrackLabel(string? title, string? partTitle)
        => partTitle?.Contains(' ') == true ? partTitle : title;

    internal static string? Byline(string? title, string? partTitle, string? author)
    {
        var context = partTitle?.Contains(' ') == true ? title : partTitle;
        return string.IsNullOrWhiteSpace(context) ? author
            : string.IsNullOrWhiteSpace(author) ? context : $"{author} · {context}";
    }

    internal static string FormatDuration(double seconds, int partDuration)
        => FormatTime(ListeningPresentation.DisplayDuration(seconds, partDuration));

    private static string RateLabel(double rate) => $"{(rate > 0 ? rate : 1):0.##}×";

    private static string ModeText(int mode)
        => ResourceToolkit.GetLocalizedString(mode switch
        {
            PlaybackOrder.Shuffle => StringNames.PlaylistShuffle,
            PlaybackOrder.RepeatAll => StringNames.PlaylistRepeatAll,
            _ => StringNames.PlaylistSequential,
        });

    internal static string ModeHint(int mode)
        => $"{ResourceToolkit.GetLocalizedString(StringNames.PlaylistPlaybackMode)} · {ModeText(mode)}";

    internal static Visibility ShowSequential(int mode) => mode == PlaybackOrder.Sequential ? Visibility.Visible : Visibility.Collapsed;

    internal static Visibility ShowShuffle(int mode) => mode == PlaybackOrder.Shuffle ? Visibility.Visible : Visibility.Collapsed;

    internal static Visibility ShowRepeatAll(int mode) => mode == PlaybackOrder.RepeatAll ? Visibility.Visible : Visibility.Collapsed;

    internal static string FormatTime(double seconds)
    {
        var duration = TimeSpan.FromSeconds(double.IsFinite(seconds) && seconds > 0 ? seconds : 0);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration:mm\\:ss}"
            : duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateLayoutForWidth(e.NewSize.Width);

    private void UpdateLayoutForWidth(double width)
    {
        var small = IsFloating || width < 420;
        PlayPause.Width = PlayPause.Height = small ? 38 : 52;
        PlayMark.FontSize = PauseMark.FontSize = small ? 22 : 26;
        Transport.Spacing = width < 330 ? 0 : 8;
        Previous.Visibility = Next.Visibility = width >= 136 ? Visibility.Visible : Visibility.Collapsed;
        Backward.Visibility = Forward.Visibility = !IsFloating && width >= 730 ? Visibility.Visible : Visibility.Collapsed;
        ModeLabel.Visibility = !IsFloating && width >= 800 ? Visibility.Visible : Visibility.Collapsed;
        Speed.Visibility = !IsFloating && width >= 540 ? Visibility.Visible : Visibility.Collapsed;
        Volume.Visibility = width >= 340 ? Visibility.Visible : Visibility.Collapsed;
        FloatLyrics.Visibility = IsFloating && width >= 340 ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = Tools.Visibility = width < 250 ? Visibility.Collapsed : Visibility.Visible;
        SeekRow.Visibility = Visibility.Visible;
    }

    private double PreviewPosition(double position) => _scrubbing ? Timeline.Value : position;

    private void OnSeekPressed(object sender, PointerRoutedEventArgs args) => _scrubbing = true;

    private void OnSeekCanceled(object sender, PointerRoutedEventArgs args)
    {
        // A slider can release capture before its routed PointerReleased reaches us.
        // Defer rollback until the release has had a chance to commit the seek.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_scrubbing)
            {
                _scrubbing = false;
                Timeline.Value = ViewModel?.Player?.Position ?? 0;
            }
        });
    }

    private void OnSeekReleased(object sender, PointerRoutedEventArgs args)
    {
        _scrubbing = false;
        Seek();
    }

    private void OnSeekKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right
            or Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Home
            or Windows.System.VirtualKey.End or Windows.System.VirtualKey.PageDown or Windows.System.VirtualKey.PageUp)
        {
            Seek();
        }
    }

    private void Seek()
    {
        if (ViewModel?.Player is { IsPlaybackInitialized: true } player && Math.Abs(player.Position - Timeline.Value) >= 0.5)
        {
            ViewModel.SeekToTimestampCommand.Execute(Timeline.Value);
        }
    }

    private async void OnOpenQueueClick(object sender, RoutedEventArgs args)
    {
        var player = ViewModel;
        if (IsFloating)
        {
            await ListeningSession.ShowPlayerAsync(player);
        }

        player.IsListeningQueueOpen = !player.IsListeningQueueOpen;
    }

    private async void OnFloatLyrics(object sender, RoutedEventArgs args)
    {
        var player = ViewModel;
        ListeningSession.For(player).Mode = ListeningMode.Lyrics;
        await ListeningSession.ShowPlayerAsync(player);
    }

    private void OnModeOpening(object sender, object args)
    {
        if (sender is MenuFlyout menu && ViewModel is { } player)
        {
            for (var i = 0; i < menu.Items.Count; i++)
                ((RadioMenuFlyoutItem)menu.Items[i]).IsChecked = i == player.PlaylistModeIndex;
        }
    }

    private void OnModeClick(object sender, RoutedEventArgs args)
    {
        if (sender is RadioMenuFlyoutItem item && PlaybackMode.Flyout is MenuFlyout menu
            && ViewModel is { CanSelectListeningMode: true } player)
        {
            var index = menu.Items.IndexOf(item);
            if (index >= 0)
                player.PlaylistModeIndex = index;
        }
    }

    private async void OnSpeedClick(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: string tag } && ViewModel is { } player
            && double.TryParse(tag, CultureInfo.InvariantCulture, out var rate))
        {
            await player.ChangeSpeedAsync(rate);
        }
    }

    private async void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (sender is Slider { IsLoaded: true } && ViewModel?.Player is { IsPlaybackInitialized: true } player
            && Math.Abs(player.Volume - args.NewValue) >= 1)
        {
            await ViewModel.ChangeVolumeAsync(args.NewValue);
        }
    }
}
