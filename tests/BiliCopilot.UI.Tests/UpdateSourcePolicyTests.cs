// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.Net.Http.Headers;

namespace BiliCopilot.UI.Tests;

public class UpdateSourcePolicyTests
{
    [Theory]
    [InlineData(100, "bytes 100-999/1000", true)]
    [InlineData(0, "bytes 0-999/1000", false)]
    [InlineData(100, "bytes 99-999/1000", false)]
    [InlineData(100, "bytes 100-998/1000", false)]
    [InlineData(100, "bytes 100-999/*", false)]
    [InlineData(100, null, false)]
    public void IsCompleteResumeRange_RequiresTheExactRemainingBytes(long existing, string? header, bool expected)
        => Assert.Equal(expected, UpdateSourcePolicy.IsCompleteResumeRange(
            existing, header is null ? null : ContentRangeHeaderValue.Parse(header)));


    private const string Url = "https://github.com/o/r/releases/download/v1/file.msix";

    [Theory]
    [InlineData(UpdateDownloadMode.Auto, true, true)]
    [InlineData(UpdateDownloadMode.GitHub, true, false)]
    [InlineData(UpdateDownloadMode.Mirrors, false, true)]
    public void GetDownloadCandidates_RespectsTheSelectedSource(
        UpdateDownloadMode mode, bool includesDirect, bool includesMirror)
    {
        const string mirror = "https://mirror.example/";
        var candidates = UpdateSourcePolicy.GetDownloadCandidates(Url, [mirror], mode);

        Assert.Equal(includesDirect, candidates.Contains(Url));
        Assert.Equal(includesMirror, candidates.Contains(mirror + Url));
    }

    [Fact]
    public void GetDownloadOrder_MirrorFailureDoesNotAddGitHub()
    {
        var mirror = "https://mirror.example/" + Url;
        var probe = new UpdateSourceProbe(mirror, false, 0, false, 0);

        Assert.Equal([mirror], UpdateSourcePolicy.GetDownloadOrder([probe], Url, originalUrl: null));
    }

    [Fact]
    public void BuildCandidates_PutsDirectFirst()
    {
        var candidates = UpdateSourcePolicy.BuildCandidates(Url, ["https://gh-proxy.com"]);

        Assert.Equal(
            [Url, "https://gh-proxy.com/" + Url],
            candidates);
    }

    [Fact]
    public void BuildCandidates_PreservesMirrorOrder()
    {
        var candidates = UpdateSourcePolicy.BuildCandidates(
            Url,
            ["https://a.example", "https://b.example"]);

        Assert.Equal("https://b.example/" + Url, candidates[^1]);
    }

    [Fact]
    public void BuildCandidates_AddsTrailingSlashOnlyOnce()
        => Assert.Equal(
            ["https://a.example/" + Url],
            UpdateSourcePolicy.BuildCandidates(Url, ["https://a.example/"]).Skip(1));

    [Fact]
    public void BuildCandidates_SkipsNonHttpsAndBlankPrefixes()
    {
        var candidates = UpdateSourcePolicy.BuildCandidates(
            Url,
            [null, string.Empty, "  ", "http://insecure.example", "ftp://x"]);

        Assert.Single(candidates);
    }

    [Fact]
    public void BuildCandidates_DeduplicatesMirrors()
    {
        var candidates = UpdateSourcePolicy.BuildCandidates(
            Url,
            ["https://a.example", "https://a.example/"]);

        Assert.Equal(2, candidates.Count);
    }

    [Fact]
    public void BuildCandidates_WithBlankUrl_ReturnsEmpty()
        => Assert.Empty(UpdateSourcePolicy.BuildCandidates("  ", ["https://a.example"]));

    [Fact]
    public void Select_PrefersRememberedOnlyWhenEquallyFast()
    {
        var probes = new[]
        {
            new UpdateSourceProbe("other", Succeeded: true, ElapsedMs: 3000, SupportsRange: true, TotalBytes: 10),
            new UpdateSourceProbe("remembered", Succeeded: true, ElapsedMs: 3000, SupportsRange: true, TotalBytes: 10),
        };

        Assert.Equal("remembered", UpdateSourcePolicy.Select(probes, "remembered"));
    }

    [Fact]
    public void Select_IgnoresRememberedSourceWhenItFailed()
    {
        var probes = new[]
        {
            new UpdateSourceProbe("remembered", Succeeded: false, ElapsedMs: 0, SupportsRange: false, TotalBytes: 0),
            new UpdateSourceProbe("fast", Succeeded: true, ElapsedMs: 500, SupportsRange: true, TotalBytes: 10),
        };

        Assert.Equal("fast", UpdateSourcePolicy.Select(probes, "remembered"));
    }

    [Fact]
    public void Select_PicksFastestWhenNoMemory()
    {
        var probes = new[]
        {
            new UpdateSourceProbe("a", Succeeded: true, ElapsedMs: 800, SupportsRange: true, TotalBytes: 10),
            new UpdateSourceProbe("b", Succeeded: true, ElapsedMs: 200, SupportsRange: true, TotalBytes: 10),
            new UpdateSourceProbe("c", Succeeded: true, ElapsedMs: 500, SupportsRange: true, TotalBytes: 10),
        };

        Assert.Equal("b", UpdateSourcePolicy.Select(probes, null));
    }

    [Fact]
    public void Select_ReturnsNullWhenAllFailed()
    {
        var probes = new[]
        {
            new UpdateSourceProbe("a", Succeeded: false, ElapsedMs: 0, SupportsRange: false, TotalBytes: 0),
            new UpdateSourceProbe("b", Succeeded: false, ElapsedMs: 0, SupportsRange: false, TotalBytes: 0),
        };

        Assert.Null(UpdateSourcePolicy.Select(probes, "a"));
    }

    [Fact]
    public void Select_WithEmptyProbes_ReturnsNull()
    {
        Assert.Null(UpdateSourcePolicy.Select([], "a"));
        Assert.Null(UpdateSourcePolicy.Select(null, "a"));
    }

    [Fact]
    public void Select_WithSingleAvailableSource_ReturnsIt()
        => Assert.Equal(
            "only",
            UpdateSourcePolicy.Select([new UpdateSourceProbe("only", true, 10, true, 5)], null));

    [Fact]
    public void GetDownloadOrder_FasterSourceBeatsSlowRememberedSource()
    {
        var probes = new UpdateSourceProbe[]
        {
            new(Url, true, 200, true, 100),
            new("https://fast.example/" + Url, true, 10, true, 100),
            new("https://remembered.example/" + Url, true, 50, true, 100),
        };

        Assert.Equal([probes[1].Url, probes[2].Url, Url], UpdateSourcePolicy.GetDownloadOrder(probes, probes[2].Url, Url));
    }

    [Fact]
    public void GetDownloadOrder_AllProbesFail_StillAttemptsDirectAndMirrorsOnce()
    {
        var mirror = "https://mirror.example/" + Url;
        var probes = new UpdateSourceProbe[]
        {
            new(mirror, false, 1, false, 0),
            new(Url, false, 2, false, 0),
            new(mirror, false, 3, false, 0),
        };

        Assert.Equal([Url, mirror], UpdateSourcePolicy.GetDownloadOrder(probes, mirror, Url));
    }

    [Fact]
    public void GetDownloadOrder_FailedRememberedSourceDoesNotPreemptHealthySource()
    {
        var mirror = "https://mirror.example/" + Url;
        var probes = new UpdateSourceProbe[]
        {
            new(mirror, false, 1, false, 0),
            new(Url, true, 2, true, 100),
        };

        Assert.Equal([Url, mirror], UpdateSourcePolicy.GetDownloadOrder(probes, mirror, Url));
    }

    [Theory]
    [InlineData(1, true, "fast")]
    [InlineData(90, true, "partial")]
    [InlineData(90, false, "fast")]
    [InlineData(101, true, "fast")]
    public void ResumableBytesCountOnlyWhenTheyReduceRemainingTime(int existing, bool supportsRange, string first)
    {
        UpdateSourceProbe[] probes = [new("fast", true, 100, true, 100), new("partial", true, 500, supportsRange, 100)];
        var order = UpdateSourcePolicy.GetDownloadOrder(probes, null, null, url => url == "partial" ? existing : 0);
        Assert.Equal(first, order[0]);
    }

    [Theory]
    [InlineData(9, 0, 1000, false)]
    [InlineData(10, 0, 1000, true)]
    [InlineData(10, 0, 1500000, false)]
    [InlineData(10, 10000000, 10000100, false)]
    public void SlowStartDoesNotDiscardSignificantProgress(int seconds, long existing, long written, bool expected)
        => Assert.Equal(expected, UpdateSourcePolicy.ShouldSwitchSource(TimeSpan.FromSeconds(seconds), existing, written, 100000000));
}
