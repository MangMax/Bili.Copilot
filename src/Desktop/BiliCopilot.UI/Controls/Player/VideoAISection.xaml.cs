// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Controls.AI;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Pages;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 视频 AI 区块.
/// </summary>
public sealed partial class VideoAISection : AIControlBase
{
    private AIViewModel? _owner;
    private VideoTaskSession? _tasks;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoAISection"/> class.
    /// </summary>
    public VideoAISection()
    {
        InitializeComponent();
        Conversation.ReviewFocusTarget = ChatTab;
        Loaded += (_, _) => Observe(ViewModel);
        Unloaded += (_, _) =>
        {
            if (!IsLoaded)
            {
                Observe(null);
            }
        };
    }

    internal static string FormatTime(int seconds)
        => seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:D2}:{seconds % 60:D2}" : $"{seconds / 60:D2}:{seconds % 60:D2}";

    internal static string SeekLabel(int seconds, string title)
        => string.Format(CultureInfo.CurrentCulture, Text(StringNames.VideoTaskSeek), FormatTime(seconds), title);

    protected override void OnViewModelChanged(AIViewModel? oldValue, AIViewModel? newValue)
    {
        if (IsLoaded)
        {
            Observe(newValue);
        }
    }

    private static string Text(StringNames key) => ResourceToolkit.GetLocalizedString(key);

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void Observe(AIViewModel? owner)
    {
        _owner?.PropertyChanged -= OnOwnerChanged;
        _tasks?.Changed -= OnTaskChanged;
        if (_tasks?.Phase is VideoTaskPhase.Resolving or VideoTaskPhase.Confirming)
        {
            _tasks.Cancel();
        }

        if (_owner?.IsReviewing == true)
        {
            _owner.DismissReviewCommand.Execute(default);
        }

        _owner = owner;
        _tasks = owner?.VideoTasks;
        _owner?.PropertyChanged += OnOwnerChanged;
        _tasks?.Changed += OnTaskChanged;
        if (owner is not null)
        {
            owner.InitializeCommand.Execute(default);
            Modes.SelectedItem = _tasks?.Chapters == true ? ChaptersTab : SummaryTab;
            Render();
        }
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AIViewModel.VideoTasks))
        {
            Observe(ViewModel);
        }
        else if (e.PropertyName == nameof(AIViewModel.CurrentModel))
        {
            ShowSource(_tasks?.Preview);
        }
    }

    private void ShowSource(VideoTaskDraft? draft)
    {
        var selected = _owner?.CurrentModel;
        var route = draft?.Route;
        SourceModel.Visibility = Show(route is not null && (route.ConnectionId != selected?.ConnectionId
            || route.ModelId != selected.ModelId || route.Effort != selected.Effort));
        SourceModel.Text = route is null ? string.Empty
            : string.Format(CultureInfo.CurrentCulture, Text(StringNames.ModelSourceLabel), AIViewModel.FormatModel(route));
        ToolTipService.SetToolTip(SourceModel, SourceModel.Text);
    }

    private void OnModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_owner is null || sender.SelectedItem is not { } selected)
        {
            return;
        }

        if (selected == ChatTab)
        {
            if (_tasks?.Phase is VideoTaskPhase.Resolving or VideoTaskPhase.Confirming)
            {
                _tasks.Cancel();
            }

            _owner.InitializeCommand.Execute(default);
        }
        else
        {
            if (_owner.IsReviewing)
            {
                _owner.DismissReviewCommand.Execute(default);
            }

            _tasks?.Select(selected == ChaptersTab);
        }

        Render();
    }

    private void OnTaskChanged(object? sender, EventArgs args) => Render();

    private void Render()
    {
        var tasks = _tasks;
        var chat = Modes.SelectedItem == ChatTab;
        var chapters = Modes.SelectedItem == ChaptersTab;
        var phase = tasks?.Phase ?? VideoTaskPhase.Unavailable;
        var pending = tasks?.PendingRoute;
        var busy = tasks?.IsBusy == true;
        var requesting = pending is not null || busy;
        var draft = requesting ? null : tasks?.Preview;
        var input = tasks?.Input;
        var duration = input?.DurationSeconds > 0 ? FormatTime((int)input.DurationSeconds) : Text(StringNames.VideoTaskNoDuration);

        Conversation.Visibility = Show(chat);
        TaskView.Visibility = Show(!chat);
        SummaryTab.IsEnabled = !busy || tasks?.Chapters == false;
        ChaptersTab.IsEnabled = !busy || tasks?.Chapters == true;
        var missingModel = phase == VideoTaskPhase.MissingModel;
        var failed = phase is VideoTaskPhase.Unavailable or VideoTaskPhase.Failed;
        var idle = !requesting && draft is null;
        EpisodeInfo.Visibility = Show(input is not null);
        Episode.MaxLines = pending is null ? 2 : 0;
        Episode.Text = input?.Title ?? string.Empty;
        ToolTipService.SetToolTip(Episode, Episode.Text);
        Duration.Text = $"{Text(StringNames.VideoTaskSource)} · {duration}";
        Intro.Visibility = Show(idle || busy);
        IntroGlyph.Glyph = (string)Application.Current.Resources[failed ? "IconDismissCircle"
            : chapters ? "IconDocumentBulletList" : "IconSparkleFilled"];
        Heading.Text = Text(missingModel ? StringNames.NoAIModel : busy || failed
            ? chapters ? StringNames.VideoTaskChapters : StringNames.VideoSummarize
            : chapters ? StringNames.VideoTaskChaptersLead : StringNames.VideoTaskSummaryLead);
        Status.Text = phase switch
        {
            VideoTaskPhase.Resolving => Text(StringNames.VideoTaskResolving),
            VideoTaskPhase.Generating => Text(StringNames.Generating),
            VideoTaskPhase.MissingModel => Text(StringNames.VideoTaskModelHint),
            VideoTaskPhase.Canceled => Text(StringNames.VideoTaskCanceled),
            VideoTaskPhase.Unavailable => Text(StringNames.VideoTaskUnavailable),
            VideoTaskPhase.Failed => tasks?.Error ?? Text(StringNames.VideoTaskFailed),
            VideoTaskPhase.Ready when draft is null => Text(chapters ? StringNames.VideoTaskChaptersHint : StringNames.VideoTaskSummaryHint),
            _ => string.Empty,
        };
        Status.Visibility = Show(Status.Text.Length > 0);
        Progress.IsIndeterminate = busy;
        Progress.Visibility = Show(busy);
        Consent.Visibility = ConfirmButton.Visibility = Show(pending is not null);
        RequestActions.Visibility = Show(requesting);
        Model.Text = pending is null ? string.Empty : AIViewModel.FormatModel(pending);
        Endpoint.Text = pending?.Endpoint ?? string.Empty;
        ToolScope.Visibility = Show(pending?.UseTools == true);
        Preview.Visibility = Show(draft is not null);
        ShowSource(draft);
        StartModel.Visibility = Show(idle && tasks is not null);
        SummaryText.Text = draft?.Result.Summary ?? string.Empty;
        SummaryText.Visibility = Show(SummaryText.Text.Length > 0);
        TimePoints.ItemsSource = draft?.Result.Chapters;
        Segments.Visibility = Show(draft?.Result.Chapters.Count > 0);
        SegmentTitle.Text = Text(!chapters ? StringNames.VideoTaskMoments
            : tasks?.CanApply == true ? StringNames.VideoTaskDraft : StringNames.VideoTaskApplied);
        ChapterActions.Visibility = Show(chapters);
        ApplyButton.Visibility = Show(tasks?.CanApply == true);
        ApplyButton.Content = Text(tasks?.CanUndo == true ? StringNames.VideoTaskReplace : StringNames.VideoTaskApply);
        UndoButton.Visibility = Show(tasks?.CanUndo == true);
        DiscardButton.Visibility = Show(tasks?.CanDiscard == true);
        StartActions.Visibility = Show(!requesting && (idle || missingModel));
        SettingsButton.Visibility = Show(missingModel);
        GenerateButton.Visibility = Show(tasks is not null && idle);
        GenerateButton.Content = Text(missingModel || failed ? StringNames.Retry
            : chapters ? StringNames.VideoTaskGenerateChapters : StringNames.VideoTaskGenerateSummary);
        TaskView.ChangeView(null, 0, null, true);
    }

    private void OnSettings(object sender, RoutedEventArgs args)
        => this.Get<NavigationViewModel>().NavigateTo(typeof(SettingsPage), SettingsSection.AIService);

    private void OnCopy(object sender, RoutedEventArgs args)
    {
        if (_tasks?.Preview?.Result is not { } result)
        {
            return;
        }

        var lines = result.Chapters.Select(item => $"{FormatTime(item.Seconds)}  {item.Title}");
        var content = string.Join(Environment.NewLine, lines);
        if (!string.IsNullOrWhiteSpace(result.Summary))
        {
            content = string.IsNullOrEmpty(content) ? result.Summary : $"{result.Summary}\n\n{content}";
        }

        var data = new DataPackage();
        data.SetText(content);
        try
        {
            Clipboard.SetContent(data);
        }
        catch (Exception)
        {
            this.Get<AppViewModel>().ShowTipCommand.Execute((Text(StringNames.VideoTaskCopyFailed), InfoType.Error));
            return;
        }

        this.Get<AppViewModel>().ShowTipCommand.Execute((Text(StringNames.Copied), InfoType.Success));
    }

    private async void OnGenerate(object sender, RoutedEventArgs args)
    {
        if (_tasks is { } tasks)
        {
            await tasks.PrepareAsync();
        }
    }

    private async void OnConfirm(object sender, RoutedEventArgs args)
    {
        if (_tasks is { } tasks)
        {
            await tasks.ConfirmAsync();
        }
    }

    private void OnCancel(object sender, RoutedEventArgs args) => _tasks?.Cancel();

    private void OnApply(object sender, RoutedEventArgs args)
    {
        _tasks?.Apply();
        if (ApplyButton.Visibility == Visibility.Collapsed && UndoButton.Visibility == Visibility.Visible)
        {
            UndoButton.Focus(FocusState.Programmatic);
        }
    }

    private void OnUndo(object sender, RoutedEventArgs args)
    {
        _tasks?.Undo();
        if (UndoButton.Visibility == Visibility.Collapsed && ApplyButton.Visibility == Visibility.Visible)
        {
            ApplyButton.Focus(FocusState.Programmatic);
        }
    }

    private void OnDiscard(object sender, RoutedEventArgs args) => _tasks?.Discard();

    private async void OnSeek(object sender, RoutedEventArgs args)
    {
        if (_owner is not null && sender is FrameworkElement { DataContext: VideoChapter item })
        {
            await _owner.SeekVideoTaskAsync(item);
        }
    }
}
