// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Core;

public enum ListeningSymbol { Sequential, Shuffle, RepeatAll, Queue, Lyrics, Float, Muted, Quiet, Medium, Loud }

public sealed partial class ListeningIcon : UserControl
{
    private UIElement? _mark;

    public ListeningIcon()
    {
        InitializeComponent();
        Kind = ListeningSymbol.Sequential;
    }

    public ListeningSymbol Kind
    {
        get;
        set
        {
            if (field == value && _mark is not null)
            {
                return;
            }

            _mark?.Visibility = Visibility.Collapsed;

            field = value;
            _mark = value switch
            {
                ListeningSymbol.Shuffle => ShuffleMark,
                ListeningSymbol.RepeatAll => RepeatAllMark,
                ListeningSymbol.Queue => QueueMark,
                ListeningSymbol.Lyrics => LyricsMark,
                ListeningSymbol.Float => FloatMark,
                ListeningSymbol.Muted => MutedMark,
                ListeningSymbol.Quiet => QuietMark,
                ListeningSymbol.Medium => MediumMark,
                ListeningSymbol.Loud => LoudMark,
                _ => SequentialMark,
            };
            _mark.Visibility = Visibility.Visible;
        }
    }
}
