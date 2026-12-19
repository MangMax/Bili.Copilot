// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningPreferencesTests
{
    [Fact]
    public void ChangesSurviveReloadAndReusePlayerMenuValues()
    {
        NavigationTestServices.Settings.Value = new()
        {
            [SettingNames.ListeningEntrance] = VerseEntranceKind.Duet,
            [SettingNames.ListeningLastMini] = ListeningMiniMode.Queue,
        };
        var prefs = new ListeningPreferences();
        Assert.Equal(1, prefs.Entrance);
        Assert.Equal(ListeningMiniMode.Compact, prefs.InitialMini);
        prefs.StartMini = 3;
        prefs.Backdrop = 2;
        prefs.Segments = false;
        prefs.Offset = -2.3;
        var reloaded = new ListeningPreferences();
        Assert.Equal(ListeningMiniMode.Queue, reloaded.InitialMini);
        Assert.Equal(AtmosphereKind.Still, NavigationTestServices.Settings.Value[SettingNames.ListeningBackdrop]);
        Assert.False(reloaded.Segments);
        Assert.Equal(-2.3, reloaded.Offset);
    }

    [Fact]
    public void RejectsEmptyInputAndClampsOutOfRangeValues()
    {
        NavigationTestServices.Settings.Value = new();
        var prefs = new ListeningPreferences { StartView = 2, Offset = 1.27, MiniWidth = 800, InactiveOpacity = 0 };
        prefs.Offset = double.NaN;
        prefs.StartView = -1;
        var reloaded = new ListeningPreferences();
        Assert.Equal(2, reloaded.StartView);
        Assert.Equal(1.3, reloaded.Offset);
        Assert.Equal(540, reloaded.MiniWidth);
        Assert.Equal(20, reloaded.InactiveOpacity);
    }

    [Fact]
    public void ResetRestoresListeningDefaultsAndPreservesVideoStepsAndWindowMemory()
    {
        NavigationTestServices.Settings.Value = new()
        {
            [SettingNames.StepForwardSecond] = 16d,
            [SettingNames.StepBackwardSecond] = 8d,
            [SettingNames.ListeningLastMini] = ListeningMiniMode.Lyrics,
        };
        var prefs = new ListeningPreferences { Forward = 5, Backward = 3, FollowDelay = 0, StartMini = 3, Drift = false };
        Assert.Equal(5, prefs.ForwardSeconds);
        Assert.Equal(3, prefs.BackwardSeconds);
        var notifications = new List<string?>();
        prefs.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        prefs.Reset();
        Assert.Equal(string.Empty, Assert.Single(notifications));
        var reloaded = new ListeningPreferences();
        Assert.Equal(16, reloaded.ForwardSeconds);
        Assert.Equal(8, reloaded.BackwardSeconds);
        Assert.Equal(6, reloaded.FollowDelay);
        Assert.True(reloaded.Drift);
        Assert.Equal(ListeningMiniMode.Compact, reloaded.InitialMini);
        reloaded.StartMini = 3;
        Assert.Equal(ListeningMiniMode.Lyrics, reloaded.InitialMini);
    }
}
