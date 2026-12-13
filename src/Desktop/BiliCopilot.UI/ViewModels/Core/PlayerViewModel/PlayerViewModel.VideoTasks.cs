// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.ViewModels.Items;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    private IReadOnlyList<ChapterItemViewModel> _platformChapters = [];
    private bool _showingGeneratedChapters;

    partial void ResetVideoTasks()
    {
        if (Connector is VideoConnectorViewModel video)
        {
            video.AI.ResetVideo();
        }

        _platformChapters = [];
        _showingGeneratedChapters = false;
    }

    // Keep the platform response independent of the locally selected list, even if it arrives later.
    private void SetPlatformChapters(IReadOnlyList<ChapterItemViewModel> chapters)
    {
        _platformChapters = chapters;
        if (!_showingGeneratedChapters && chapters.Count > 0)
        {
            ShowChapters(chapters);
        }
    }

    internal bool ProjectVideoChapters(IReadOnlyList<VideoChapter>? chapters)
    {
        if (!IsSessionCurrent() || IsConnecting || IsVideoPreview || chapters?.Count == 0)
        {
            return false;
        }

        if (chapters is null)
        {
            _showingGeneratedChapters = false;
            ShowChapters(_platformChapters);
            return true;
        }

        var items = new List<ChapterItemViewModel>(chapters.Count);
        var duration = Player.Duration;
        for (var i = 0; i < chapters.Count; i++)
        {
            var chapter = chapters[i];
            if (chapter.Seconds < 0 || (duration > 0 && chapter.Seconds >= duration)
                || (i > 0 && chapter.Seconds <= chapters[i - 1].Seconds))
            {
                return false;
            }

            var end = i + 1 < chapters.Count ? chapters[i + 1].Seconds : duration;
            items.Add(new ChapterItemViewModel(i, chapter.Title, chapter.Seconds, end, SelectChapterAsync));
        }

        _showingGeneratedChapters = true;
        ShowChapters(items);
        return true;
    }

    private void ShowChapters(IReadOnlyList<ChapterItemViewModel> items)
    {
        Chapters.Clear();
        foreach (var item in items)
        {
            Chapters.Add(item);
        }

        UpdateChapterPosition();
        IsChapterListAvailable = Chapters.Count > 0;
        ChapterInitialized?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateChapterPosition()
    {
        var position = Player.Position;
        foreach (var chapter in Chapters)
        {
            var end = chapter.EndPosition > chapter.Position ? chapter.EndPosition : Player.Duration;
            chapter.IsPlaying = position >= chapter.Position && position < end;
            chapter.IsPlayed = end > chapter.Position && position >= end;
        }
    }
}
