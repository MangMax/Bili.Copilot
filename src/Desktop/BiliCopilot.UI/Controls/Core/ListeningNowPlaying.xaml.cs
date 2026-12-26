// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using System.Globalization;

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ListeningNowPlaying : ListeningTransportBase
{
    public ListeningNowPlaying()
    {
        InitializeComponent();
        BindPlaybackMode(PlaybackMode);
    }

    internal void ApplyPreferences()
    {
        var prefs = ListeningPreferences.Current;
        var backward = prefs.BackwardSeconds;
        var forward = prefs.ForwardSeconds;
        BackwardLabel.Text = $"−{backward:0.##}s";
        ForwardLabel.Text = $"+{forward:0.##}s";
        SetStepHint(Backward, StringNames.BackwardTemplate, backward);
        SetStepHint(Forward, StringNames.ForwardTemplate, forward);
        UpdateLayoutForWidth(ActualWidth);
    }

    private static void SetStepHint(Button button, StringNames key, double step)
    {
        var text = string.Format(ResourceToolkit.GetLocalizedString(key), step);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
        ToolTipService.SetToolTip(button, text);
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

    internal void SetProgram(ListeningProgram? program) => Timeline.Program = program;

    internal void FocusPlayback() => PlayPause.Focus(FocusState.Programmatic);

    internal static string PlayLabel(bool playing, bool busy)
        => ResourceToolkit.GetLocalizedString(busy ? StringNames.Loading : playing ? StringNames.Pause : StringNames.Play);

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

    internal static string ModeText(int mode)
        => ResourceToolkit.GetLocalizedString(mode switch
        {
            PlaybackOrder.Shuffle => StringNames.PlaylistShuffle,
            PlaybackOrder.RepeatAll => StringNames.PlaylistRepeatAll,
            _ => StringNames.PlaylistSequential,
        });

    internal static string ModeHint(int mode)
        => $"{ResourceToolkit.GetLocalizedString(StringNames.PlaylistPlaybackMode)} · {ModeText(mode)}";

    internal static ListeningSymbol ModeSymbol(int mode) => mode switch
    {
        PlaybackOrder.Shuffle => ListeningSymbol.Shuffle,
        PlaybackOrder.RepeatAll => ListeningSymbol.RepeatAll,
        _ => ListeningSymbol.Sequential,
    };

    internal static ListeningSymbol VolumeSymbol(bool muted, double volume) => volume switch
    {
        _ when muted || volume <= 0 => ListeningSymbol.Muted,
        <= 33 => ListeningSymbol.Quiet,
        <= 66 => ListeningSymbol.Medium,
        _ => ListeningSymbol.Loud,
    };

    internal static string FormatTime(double seconds)
    {
        var duration = TimeSpan.FromSeconds(double.IsFinite(seconds) && seconds > 0 ? Math.Round(seconds, 3) : 0);
        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration:mm\\:ss}"
            : duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
    }

    private void OnSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateLayoutForWidth(e.NewSize.Width);

    private void UpdateLayoutForWidth(double width)
    {
        var small = IsFloating || width < 310;
        PlayPause.Width = PlayPause.Height = small ? 38 : 56;
        PlayMark.FontSize = PauseMark.FontSize = small ? 22 : 26;
        Transport.Spacing = width < 350 ? 0 : width < 490 ? 6 : 12;
        Previous.Visibility = Next.Visibility = width >= (IsFloating ? 300 : 136) ? Visibility.Visible : Visibility.Collapsed;
        Backward.Visibility = Forward.Visibility = ListeningPreferences.Current.SeekButtons && !IsFloating && width >= 450 ? Visibility.Visible : Visibility.Collapsed;
        ModeLabel.Visibility = width >= (IsFloating ? 500 : 620) ? Visibility.Visible : Visibility.Collapsed;
        Speed.Visibility = !IsFloating && width >= 330 ? Visibility.Visible : Visibility.Collapsed;
        Volume.Visibility = width >= 310 ? Visibility.Visible : Visibility.Collapsed;
        FloatLyrics.Visibility = IsFloating && width >= 250 ? Visibility.Visible : Visibility.Collapsed;
        Options.Visibility = Tools.Visibility = width < 250 ? Visibility.Collapsed : Visibility.Visible;
        SeekRow.Visibility = Visibility.Visible;
    }

    internal event Action<ListeningMiniMode>? MiniModeRequested;

    private ListeningMiniMode _miniMode;

    internal void SetMiniMode(ListeningMiniMode mode)
    {
        if (_miniMode == mode)
        {
            return;
        }

        _miniMode = mode;
        UpdateModeButton(FloatLyrics, mode == ListeningMiniMode.Lyrics, StringNames.ListeningLyricsTab);
        UpdateModeButton(OpenQueue, mode == ListeningMiniMode.Queue, StringNames.ListeningQueueTitle);
    }

    private static void UpdateModeButton(Button button, bool selected, StringNames label)
    {
        if (selected)
        {
            button.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"];
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
        }

        var hint = ResourceToolkit.GetLocalizedString(selected ? StringNames.ListeningCompact : label);
        ToolTipService.SetToolTip(button, hint);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, hint);
    }

    private void OnOpenQueueClick()
    {
        if (IsFloating)
        {
            MiniModeRequested?.Invoke(ListeningMiniMode.Queue);
        }
        else if (ViewModel is { } player)
        {
            player.IsListeningQueueOpen = !player.IsListeningQueueOpen;
        }
    }

    private void OnFloatLyrics()
        => MiniModeRequested?.Invoke(ListeningMiniMode.Lyrics);

    private void OnSpeedOpening()
    {
        if (Speed.Flyout is MenuFlyout menu && ViewModel?.Player is { } player)
        {
            foreach (var item in menu.Items.OfType<RadioMenuFlyoutItem>())
            {
                item.IsChecked = item.Tag is string tag && double.TryParse(tag, CultureInfo.InvariantCulture, out var rate)
                    && rate == player.PlaybackRate;
            }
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
}
