// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.Visor;

namespace BiliCopilot.UI.Tests;

public sealed class WheelScrollManagerTests
{
    [Theory]
    [InlineData(3u)]
    [InlineData(7u)]
    [InlineData(12u)]
    [InlineData(20u)]
    public void DisabledNeverWritesEvenWhenWindowsChanges(uint initial)
    {
        var wheel = new Wheel(initial);
        using (var manager = wheel.CreateManager(enabled: false))
        {
            manager.CheckAndAdjust(true);
            Assert.Equal(initial, wheel.Lines);
            wheel.Lines = 9;
            manager.CheckAndAdjust(false);
        }

        Assert.Empty(wheel.Writes);
        Assert.Equal(9u, wheel.Lines);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(12u)]
    [InlineData(20u)]
    [InlineData(uint.MaxValue)]
    public void AccelerationPreservesNoScrollPageScrollAndFasterSpeeds(uint initial)
    {
        var wheel = new Wheel(initial);
        using (var manager = wheel.CreateManager())
        {
            manager.CheckAndAdjust(true);
            manager.CheckAndAdjust(false);
        }

        Assert.Empty(wheel.Writes);
        Assert.Equal(initial, wheel.Lines);
    }

    [Fact]
    public void FocusRestoresOnlyItsOwnChangeAndReadsTheNextBaselineOnEntry()
    {
        var wheel = new Wheel(7);
        using var manager = wheel.CreateManager();
        manager.CheckAndAdjust(false);
        wheel.Lines = 5;
        manager.CheckAndAdjust(true);
        manager.CheckAndAdjust(true);
        Assert.Equal(12u, wheel.Lines);
        manager.CheckAndAdjust(false);
        Assert.Equal(5u, wheel.Lines);

        wheel.Lines = 9;
        manager.CheckAndAdjust(true);
        manager.Initialize(expectedSpeed: 12, enabled: false);
        Assert.Equal(9u, wheel.Lines);
        manager.CheckAndAdjust(true);
        Assert.Equal([12u, 5u, 12u, 9u], wheel.Writes);
    }

    [Fact]
    public void WindowsChangeWhileAcceleratedSurvivesFocusAndShutdown()
    {
        var wheel = new Wheel(7);
        using (var manager = wheel.CreateManager())
        {
            manager.CheckAndAdjust(true);
            wheel.Lines = 8;
            manager.CheckAndAdjust(true);
            manager.CheckAndAdjust(true);
            manager.CheckAndAdjust(false);
        }

        Assert.Equal([12u], wheel.Writes);
        Assert.Equal(8u, wheel.Lines);
    }

    [Fact]
    public void DisableRechecksWindowsEvenWithoutAnotherTimerTick()
    {
        var wheel = new Wheel(3);
        using var manager = wheel.CreateManager();
        manager.CheckAndAdjust(true);
        wheel.Lines = 4;
        manager.IsEnabled = false;

        Assert.Equal([12u], wheel.Writes);
        Assert.Equal(4u, wheel.Lines);
    }

    [Fact]
    public void ShutdownAfterReinitializationRestoresTheValueBeforeAccelerationOnce()
    {
        var wheel = new Wheel(6);
        var manager = wheel.CreateManager();
        manager.CheckAndAdjust(true);
        manager.Initialize(expectedSpeed: 12);
        manager.Dispose();
        manager.CheckAndAdjust(true);

        Assert.Equal([12u, 6u], wheel.Writes);
        Assert.Equal(6u, wheel.Lines);
    }

    [Fact]
    public void FailedReadOrWriteDoesNotGrantPermissionToRestore()
    {
        var wheel = new Wheel(3) { CanRead = false };
        using var manager = wheel.CreateManager();
        manager.CheckAndAdjust(true);
        Assert.Empty(wheel.Writes);

        wheel.CanRead = true;
        wheel.CanWrite = false;
        manager.CheckAndAdjust(true);
        Assert.Equal(3u, wheel.Lines);
        wheel.CanWrite = true;
        wheel.Lines = 12;
        manager.CheckAndAdjust(false);

        Assert.Equal([12u], wheel.Writes);
        Assert.Equal(12u, wheel.Lines);
    }

    [Fact]
    public void RestoreRetriesAfterFailureOnlyWhileTheAppliedValueStillMatches()
    {
        var wheel = new Wheel(5);
        using var manager = wheel.CreateManager();
        manager.CheckAndAdjust(true);
        wheel.CanRead = false;
        manager.IsEnabled = false;
        Assert.Equal([12u], wheel.Writes);

        wheel.CanRead = true;
        wheel.CanWrite = false;
        manager.CheckAndAdjust(false);
        Assert.Equal([12u, 5u], wheel.Writes);
        Assert.Equal(12u, wheel.Lines);
        wheel.CanWrite = true;
        wheel.Lines = 7;
        manager.CheckAndAdjust(false);

        Assert.Equal([12u, 5u], wheel.Writes);
        Assert.Equal(7u, wheel.Lines);
    }

    private sealed class Wheel(uint initial)
    {
        public uint Lines { get; set; } = initial;

        public bool CanRead { get; set; } = true;

        public bool CanWrite { get; set; } = true;

        public List<uint> Writes { get; } = [];

        public WheelScrollManager CreateManager(bool enabled = true)
        {
            var manager = new WheelScrollManager(() => CanRead ? Lines : null, Write);
            manager.Initialize(expectedSpeed: 12, enabled);
            return manager;
        }

        private bool Write(uint lines)
        {
            Writes.Add(lines);
            if (CanWrite)
            {
                Lines = lines;
            }

            return CanWrite;
        }
    }
}
