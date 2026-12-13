// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using VideoChapter = BiliCopilot.UI.AI.Models.VideoChapter;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class AIViewModel
{
    private PlayerViewModel? _videoPlayer;

    internal int VideoGeneration { get; private set; }

    internal VideoTaskSession? VideoTasks
    {
        get;
        private set => SetProperty(ref field, value);
    }

    internal void ResetVideo()
    {
        VideoGeneration++;
        var previous = VideoTasks;
        VideoTasks = null;
        previous?.Close();
        _videoPlayer = null;
        _videoView = null;
        _videoPart = null;
        QuestionDraft = string.Empty;
        Cancel();
    }

    internal async Task SeekVideoTaskAsync(VideoChapter item)
    {
        if (_videoPlayer is not { } player || VideoTasks is not { } tasks || !tasks.CanSeek(item))
        {
            return;
        }

        try
        {
            await player.ChangePositionAsync(item.Seconds);
        }
        catch (Exception)
        {
            if (tasks.CanSeek(item))
            {
                player.Window?.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.SeekFailed), InfoType.Warning);
            }
        }
    }

    private void AttachVideoTasks(PlayerViewModel player, VideoPlayerView video, VideoPart part)
    {
        _videoPlayer = player;
        var title = video.Information.Identifier.Title;
        if (video.Parts?.Count > 1 && !string.IsNullOrWhiteSpace(part.Identifier.Title))
        {
            title = $"{title} · {part.Identifier.Title}";
        }

        var input = new VideoTaskInput(video.Information.Identifier.Id, part.Identifier.Id, title, Math.Max(0, part.Duration));
        VideoTasks = new VideoTaskSession(
            input,
            () => ReferenceEquals(video, _videoView) && ReferenceEquals(part, _videoPart)
                && player.Connector is VideoConnectorViewModel connector && ReferenceEquals(connector._part, part)
                && player.IsSessionCurrent() && !player.IsConnecting && !player.IsVideoPreview,
            token => _tasks.GetRouteAsync(token, LocalModel),
            _tasks.RunAsync,
            player.ProjectVideoChapters);
    }
}
