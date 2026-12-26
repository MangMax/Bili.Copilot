// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using CommunityToolkit.Mvvm.ComponentModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BiliCopilot.UI.Toolkits;

internal enum AtmosphereKind { Aurora, Night, Still }

internal sealed partial class ListeningPreferences : ObservableObject
{
    public static ListeningPreferences Current { get; } = new();

    public int StartView
    {
        get;
        set => SaveChoice(ref field, value, 4, SettingNames.ListeningStartView);
    } = Math.Clamp(SettingsToolkit.ReadLocalInt32(SettingNames.ListeningStartView, 0), 0, 3);

    public int StartMini
    {
        get;
        set => SaveChoice(ref field, value, 4, SettingNames.ListeningStartMini);
    } = Math.Clamp(SettingsToolkit.ReadLocalInt32(SettingNames.ListeningStartMini, 0), 0, 3);

    public bool Segments
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSegments);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSegments, true);

    public bool SongHint
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSongHint);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSongHint, true);

    public bool SeekButtons
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSeekButtons);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSeekButtons, true);

    public double Backward
    {
        get;
        set => SaveNumber(ref field, value, 0, 90, 0, SettingNames.ListeningBackward);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningBackward, 0d), 0, 90);

    public double Forward
    {
        get;
        set => SaveNumber(ref field, value, 0, 90, 0, SettingNames.ListeningForward);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningForward, 0d), 0, 90);

    public bool SystemSong
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSystemSong);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSystemSong, true);

    public double FontScale
    {
        get;
        set => SaveNumber(ref field, value, 70, 150, 0, SettingNames.ListeningFontScale);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningFontScale, 100d), 70, 150);

    public double LineSpacing
    {
        get;
        set => SaveNumber(ref field, value, 75, 150, 0, SettingNames.ListeningLineSpacing);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningLineSpacing, 100d), 75, 150);

    public int Alignment
    {
        get;
        set => SaveChoice(ref field, value, 3, SettingNames.ListeningAlignment);
    } = Math.Clamp(SettingsToolkit.ReadLocalInt32(SettingNames.ListeningAlignment, 0), 0, 2);

    public double InactiveOpacity
    {
        get;
        set => SaveNumber(ref field, value, 20, 95, 0, SettingNames.ListeningInactiveOpacity);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningInactiveOpacity, 58d), 20, 95);

    public bool Secondary
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSecondary);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSecondary, true);

    public bool WordHighlight
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningWordHighlight);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningWordHighlight, true);

    public double Offset
    {
        get;
        set => SaveNumber(ref field, value, -10, 10, 1, SettingNames.ListeningOffset);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningOffset, 0d), -10, 10);

    public double Travel
    {
        get;
        set => SaveNumber(ref field, value, 0, 1200, 0, SettingNames.ListeningTravel);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningTravel, 680d), 0, 1200);

    public double FollowDelay
    {
        get;
        set => SaveNumber(ref field, value, 0, 30, 0, SettingNames.ListeningFollowDelay);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningFollowDelay, 6d), 0, 30);

    public bool TapSeek
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningTapSeek);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningTapSeek, true);

    public bool SwitchAfterMatch
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningSwitchAfterMatch);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningSwitchAfterMatch, true);

    public int Backdrop
    {
        get;
        set => SaveChoice(ref field, value, 3, SettingNames.ListeningBackdrop);
    } = Math.Clamp((int)SettingsToolkit.ReadLocalSetting(SettingNames.ListeningBackdrop, AtmosphereKind.Aurora), 0, 2);

    public double Dimming
    {
        get;
        set => SaveNumber(ref field, value, 0, 80, 0, SettingNames.ListeningDimming);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningDimming, 0d), 0, 80);

    public bool Drift
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningDrift);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningDrift, true);

    public int Entrance
    {
        get;
        set => SaveChoice(ref field, value, 4, SettingNames.ListeningEntrance);
    } = Math.Clamp((int)SettingsToolkit.ReadLocalSetting(SettingNames.ListeningEntrance, VerseEntranceKind.Rise), 0, 3);

    public double StageScale
    {
        get;
        set => SaveNumber(ref field, value, 70, 150, 0, SettingNames.ListeningStageScale);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningStageScale, 100d), 70, 150);

    public bool NextLine
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningNextLine);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningNextLine, true);

    public bool Motion
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningMotion);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningMotion, true);

    public double MiniWidth
    {
        get;
        set => SaveNumber(ref field, value, 350, 540, 0, SettingNames.ListeningMiniWidth);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningMiniWidth, 388d), 350, 540);

    public double MiniFont
    {
        get;
        set => SaveNumber(ref field, value, 14, 26, 0, SettingNames.ListeningMiniFont);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningMiniFont, 19d), 14, 26);

    public double QueueHeight
    {
        get;
        set => SaveNumber(ref field, value, 340, 720, 0, SettingNames.ListeningQueueHeight);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningQueueHeight, 456d), 340, 720);

    public bool BarTime
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningBarTime);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningBarTime, true);

    public double IdentifyDelay
    {
        get;
        set => SaveNumber(ref field, value, 0, 15, 1, SettingNames.ListeningIdentifyDelay);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningIdentifyDelay, 1.2d), 0, 15);

    public bool UseDescription
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningUseDescription);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningUseDescription, true);

    public bool UseChapters
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningUseChapters);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningUseChapters, true);

    public bool UseCaptions
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningUseCaptions);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningUseCaptions, true);

    public bool CaptionFallback
    {
        get;
        set => Save(ref field, value, SettingNames.ListeningCaptionFallback);
    } = SettingsToolkit.ReadLocalSetting(SettingNames.ListeningCaptionFallback, true);

    public double Timeout
    {
        get;
        set => SaveNumber(ref field, value, 1, 20, 0, SettingNames.ListeningTimeout);
    } = Math.Clamp(SettingsToolkit.ReadLocalSetting(SettingNames.ListeningTimeout, 5d), 1, 20);

    public double BackwardSeconds => Backward > 0 ? Backward : SettingsToolkit.ReadLocalSetting(SettingNames.StepBackwardSecond, 10d);

    public double ForwardSeconds => Forward > 0 ? Forward : SettingsToolkit.ReadLocalSetting(SettingNames.StepForwardSecond, 10d);

    public ListeningMiniMode InitialMini => StartMini == 3
        ? SettingsToolkit.ReadLocalSetting(SettingNames.ListeningLastMini, ListeningMiniMode.Compact)
        : (ListeningMiniMode)StartMini;

    private bool _resetting;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (!_resetting)
        {
            base.OnPropertyChanged(e);
        }
    }

    public void Reset()
    {
        _resetting = true;
        try
        {
            RestoreDefaults();
        }
        finally
        {
            _resetting = false;
            OnPropertyChanged(string.Empty);
        }
    }

    private void RestoreDefaults()
    {
        StartView = 0;
        StartMini = 0;
        Segments = true;
        SongHint = true;
        SeekButtons = true;
        Backward = 0;
        Forward = 0;
        SystemSong = true;
        FontScale = 100;
        LineSpacing = 100;
        Alignment = 0;
        InactiveOpacity = 58;
        Secondary = true;
        WordHighlight = true;
        Offset = 0;
        Travel = 680;
        FollowDelay = 6;
        TapSeek = true;
        SwitchAfterMatch = true;
        Backdrop = 0;
        Dimming = 0;
        Drift = true;
        Entrance = 0;
        StageScale = 100;
        NextLine = true;
        Motion = true;
        MiniWidth = 388;
        MiniFont = 19;
        QueueHeight = 456;
        BarTime = true;
        IdentifyDelay = 1.2;
        UseDescription = true;
        UseChapters = true;
        UseCaptions = true;
        CaptionFallback = true;
        Timeout = 5;
    }

    private void Save<T>(ref T field, T value, SettingNames key, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            SettingsToolkit.WriteLocalSetting(key, value);
        }
    }

    private void SaveNumber(ref double field, double value, double min, double max, int digits, SettingNames key,
        [CallerMemberName] string? name = null)
    {
        if (double.IsFinite(value))
        {
            Save(ref field, Math.Round(Math.Clamp(value, min, max), digits), key, name);
        }
    }

    private void SaveChoice(ref int field, int value, int count, SettingNames key, [CallerMemberName] string? name = null)
    {
        if (value < 0 || value >= count || !SetProperty(ref field, value, name))
        {
            return;
        }

        // The in-player menus already persist these two enum names.
        if (key == SettingNames.ListeningBackdrop)
        {
            SettingsToolkit.WriteLocalSetting(key, (AtmosphereKind)value);
        }
        else if (key == SettingNames.ListeningEntrance)
        {
            SettingsToolkit.WriteLocalSetting(key, (VerseEntranceKind)value);
        }
        else
        {
            SettingsToolkit.WriteLocalInt32(key, value);
        }
    }
}
