// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.ComponentModel;
using Humanizer;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial record DownloadPlaybackFile
{
    internal string GroupKey => EpisodeId is { } episodeId ? $"ep:{episodeId}" : $"av:{VideoId}";

    public string VersionLabel => Quality ?? Title;

    internal bool CheckAvailable()
    {
        if (File.Exists(Path))
        {
            return true;
        }

        this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing), Richasy.WinUIKernel.Share.Base.InfoType.Warning));
        return false;
    }

    internal Task PlayOnlineAsync()
    {
        var snapshot = EpisodeId is { } episodeId
            ? new MediaSnapshot(null, new EpisodeInformation(new MediaIdentifier(episodeId, null, null)))
            : new MediaSnapshot(new VideoInformation(new MediaIdentifier(VideoId, null, null), default))
            {
                PreferPart = new VideoPart(new MediaIdentifier(PartId, null, null), 0, 0),
            };
        return this.Get<AppViewModel>().OpenPlayerCommand.ExecuteAsync(snapshot);
    }
}


internal sealed record DownloadedEpisode(string Key, string Title, string Path, Uri? Cover, string[] Paths,
    IReadOnlyList<string> TypeLabels, string? Quality, bool IsMissing, DownloadPlaybackFile? Source, string? DanmakuAction)
{
    public string FileName => System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>
    /// 卡片副标题使用的文件元数据：体积与写入时间。标题已经承载了分P名，
    /// 再放一遍文件名等于两行互相重复、没有任何增量信息.
    /// </summary>
    public string MetadataText
    {
        get
        {
            if (!File.Exists(Path))
            {
                return ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing);
            }

            var info = new FileInfo(Path);
            return $"{info.Length.FormatByteSize()} · {info.LastWriteTime:d}";
        }
    }

    internal bool HasSameCard(DownloadedEpisode other)
        => (Key, Title, Path, Cover, Quality, IsMissing) == (other.Key, other.Title, other.Path, other.Cover, other.Quality, other.IsMissing)
            && Source == other.Source && DanmakuAction == other.DanmakuAction
            && TypeLabels.SequenceEqual(other.TypeLabels);
}

internal sealed partial class DownloadedEpisodeCard : ObservableObject
{
    public DownloadedEpisodeCard(DownloadedEpisode episode) => Episode = episode;

    [ObservableProperty]
    public partial DownloadedEpisode Episode { get; set; }
}

internal enum DownloadOutputKind
{
    Video,
    Audio,
    Danmaku,
    Cover,
    Subtitle,
}

internal static class ByteSizeFormatting
{
    /// <summary>
    /// 格式化字节数。Humanizer 在数值为 0 时输出小写「0 b」，在字节语义下应为「0 B」，这里统一修正.
    /// </summary>
    internal static string FormatByteSize(this long bytes) => bytes == 0 ? "0 B" : bytes.Bytes().Humanize();
}
