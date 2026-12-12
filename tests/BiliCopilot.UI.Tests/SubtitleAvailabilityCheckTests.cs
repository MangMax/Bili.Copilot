using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class SubtitleAvailabilityCheckTests
{
    private static readonly (string LanguageName, string Url, bool IsAI) HumanTrack =
        ("中文（简体）", "//i0.hdslb.com/bfs/subtitle/prod/123.srt", false);

    private static readonly (string LanguageName, string Url, bool IsAI) AiTrackByUrl =
        ("中文", "//aisubtitle.hdslb.com/bfs/ai_subtitle/prod/456.json", false);

    private static readonly (string LanguageName, string Url, bool IsAI) AiTrackByName =
        ("中文（简体, AI识别）", "//i0.hdslb.com/bfs/subtitle/prod/789.json", false);

    private static readonly (string LanguageName, string Url, bool IsAI) AiTrackByKernelFlag =
        ("中文", "//i0.hdslb.com/bfs/subtitle/prod/abc.json", true);

    [Fact]
    public void EmptyListMeansNoSubtitles()
        => Assert.Equal(SubtitleAvailabilityCheck.Result.NoSubtitles,
            SubtitleAvailabilityCheck.Evaluate([], skipAi: true));

    [Fact]
    public void NullMeansUnknown()
        => Assert.Equal(SubtitleAvailabilityCheck.Result.Unknown,
            SubtitleAvailabilityCheck.Evaluate(null, skipAi: true));

    [Fact]
    public void HumanTrackIsAvailableEvenWhenSkippingAi()
        => Assert.Equal(SubtitleAvailabilityCheck.Result.Available,
            SubtitleAvailabilityCheck.Evaluate([HumanTrack, AiTrackByUrl], skipAi: true));

    [Fact]
    public void OnlyAiTracksAreFilteredWhenSkipping()
    {
        Assert.Equal(SubtitleAvailabilityCheck.Result.OnlyAiFiltered,
            SubtitleAvailabilityCheck.Evaluate([AiTrackByUrl], skipAi: true));
        Assert.Equal(SubtitleAvailabilityCheck.Result.OnlyAiFiltered,
            SubtitleAvailabilityCheck.Evaluate([AiTrackByName], skipAi: true));
        Assert.Equal(SubtitleAvailabilityCheck.Result.OnlyAiFiltered,
            SubtitleAvailabilityCheck.Evaluate([AiTrackByKernelFlag], skipAi: true));
    }

    [Fact]
    public void OnlyAiTracksAreAvailableWhenNotSkipping()
        => Assert.Equal(SubtitleAvailabilityCheck.Result.Available,
            SubtitleAvailabilityCheck.Evaluate([AiTrackByUrl], skipAi: false));

    [Fact]
    public void MixedTracksWithoutHumanMatchAreFiltered()
        => Assert.Equal(SubtitleAvailabilityCheck.Result.OnlyAiFiltered,
            SubtitleAvailabilityCheck.Evaluate([AiTrackByUrl, AiTrackByKernelFlag], skipAi: true));
}