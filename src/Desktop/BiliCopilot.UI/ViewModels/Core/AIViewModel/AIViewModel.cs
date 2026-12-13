// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Conversation;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Models.Article;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// AI 视图模型.
/// </summary>
public sealed partial class AIViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AIViewModel"/> class.
    /// </summary>
    public AIViewModel(
        ILogger<AIViewModel> logger,
        AIConversationOrchestrator orchestrator,
        IAIPromptTemplateProvider promptTemplateProvider,
        VideoTaskService tasks)
    {
        _logger = logger;
        _orchestrator = orchestrator;
        _promptTemplates = promptTemplateProvider;
        _tasks = tasks;
        _orchestrator.StateChanged += OnConversationStateChanged;
    }

    /// <summary>
    /// 注入视频信息.
    /// </summary>
    public async void InjectVideoAsync(VideoPlayerView videoView, VideoPart videoPart, PlayerViewModel player)
    {
        ResetVideo();
        QuickItems = [];
        _articleDetail = null;
        _videoView = videoView;
        _videoPart = videoPart;
        var desc = _videoView.Information.GetExtensionIfNotNull<string>(VideoExtensionDataId.Description);
        SourceCover = _videoView.Information.Identifier.Cover?.Uri;
        SourceTitle = _videoView.Information.Identifier.Title;
        SourceSubtitle = string.IsNullOrEmpty(desc) ? _videoPart.Identifier.Title : desc;
        AttachVideoTasks(player, videoView, videoPart);
        await InitializeVideoPromptsAsync();
    }

    /// <summary>
    /// 注入文章信息.
    /// </summary>
    public async void InjectArticleAsync(ArticleDetail article)
    {
        ResetVideo();
        QuickItems = [];
        _articleDetail = article;
        SourceCover = article.Identifier.Cover?.Uri;
        SourceTitle = article.Identifier.Title;
        SourceSubtitle = article.Identifier.Summary;
        await InitializeArticlePromptsAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task InitializeAsync()
    {
        if (IsReviewing || IsGenerating)
        {
            return;
        }

        var version = ++_requestVersion;
        try
        {
            var route = await _tasks.GetRouteAsync(localChoice: LocalModel);
            if (version == _requestVersion)
            {
                ShowModel(route);
            }
        }
        catch (Exception)
        {
            if (version == _requestVersion)
            {
                ShowModel(null, StringNames.AIChatUnavailable);
            }
        }
    }

    internal VideoTaskRoute? CurrentModel => _route;

    internal ModelChoice? LocalModel { get; private set; }

    internal Task<ModelState> LoadModelsAsync() => _tasks.LoadModelsAsync();

    internal bool CanChangeModel => !IsGenerating && !IsReviewing
        && VideoTasks is not { IsBusy: true } and not { PendingRoute: not null };

    internal async Task SelectModelAsync(ModelChoice? selection)
    {
        if (!CanChangeModel)
        {
            return;
        }

        LocalModel = selection;
        VideoTasks?.Cancel();
        ShowModel(null);
        await InitializeAsync();
    }

    internal static string FormatModel(VideoTaskRoute route)
        => $"{route.Name} / {route.ModelId}" + ModelEffortLabel.Suffix(route.Effort);

    private void ShowModel(VideoTaskRoute? route, StringNames? notice = null)
    {
        _route = route;
        HasModel = route is not null;
        ModelLabel = route is null ? ResourceToolkit.GetLocalizedString(StringNames.NoAIModel) : FormatModel(route);
        ModelIdLabel = route?.ModelId ?? ResourceToolkit.GetLocalizedString(StringNames.ModelSwitch);
        EffortLabel = ModelEffortLabel.Suffix(route?.Effort);
        ModelEndpoint = route?.Endpoint ?? string.Empty;
        ModelNotice = ResourceToolkit.GetLocalizedString(notice ?? StringNames.VideoTaskModelHint);
        OnPropertyChanged(nameof(CurrentModel));
        CheckQuickItemsShown();
    }

    [RelayCommand]
    private void Clear()
    {
        Discard();
        QuestionDraft = string.Empty;
        ShowModel(null);
    }

    [RelayCommand]
    private void Discard()
    {
        DismissReview();
        _orchestrator.Cancel();
        _currentPrompt = default;
        _lastQuestion = string.Empty;
        CheckQuickItemsShown();
    }

    [RelayCommand]
    private Task RegenerateAsync()
    {
        if (_currentPrompt is not null)
        {
            return _currentPrompt.ExecuteCommand.ExecuteAsync(default);
        }

        return string.IsNullOrEmpty(_lastQuestion) ? Task.CompletedTask : AskQuestionAsync(_lastQuestion);
    }

    [RelayCommand]
    private void Cancel() => Discard();

    [RelayCommand]
    private void CopyAnswer()
    {
        if (string.IsNullOrEmpty(FinalResult))
        {
            return;
        }

        var dp = new DataPackage();
        dp.SetText(FinalResult);
        Clipboard.SetContent(dp);
        this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.Copied), InfoType.Success));
    }

    [RelayCommand]
    private Task SendQuestionAsync()
        => string.IsNullOrWhiteSpace(QuestionDraft) ? Task.CompletedTask : AskQuestionAsync(QuestionDraft);

    private static string MapProgressTip(AIConversationStage? stage)
        => stage switch
        {
            AIConversationStage.SubtitleMetadata => ResourceToolkit.GetLocalizedString(StringNames.GettingSubtitleMeta),
            AIConversationStage.SubtitleDetail => ResourceToolkit.GetLocalizedString(StringNames.GettingSubtitleInformation),
            AIConversationStage.Comments => ResourceToolkit.GetLocalizedString(StringNames.GettingHotComments),
            // 旧的文章流程没有该进度提示，保持不显示。
            AIConversationStage.ArticleContent => string.Empty,
            AIConversationStage.Summarizing => ResourceToolkit.GetLocalizedString(StringNames.Summarizing),
            AIConversationStage.Generating => ResourceToolkit.GetLocalizedString(StringNames.Generating),
            _ => string.Empty,
        };

    private static string MapErrorMessage(AIConversationSnapshot snapshot)
        => snapshot.ErrorKind switch
        {
            AIConversationErrorKind.ArticleContentEmpty => ResourceToolkit.GetLocalizedString(StringNames.ArticleContentEmpty),
            AIConversationErrorKind.None when snapshot.Warning == AIConversationWarning.NoSubtitle => ResourceToolkit.GetLocalizedString(StringNames.NoSubtitleAvailable),
            AIConversationErrorKind.None => string.Empty,
            _ => snapshot.ErrorMessage,
        };

    private static bool ShouldShowTip(AIConversationErrorKind errorKind)
        => errorKind is AIConversationErrorKind.EmptyResponse
            or AIConversationErrorKind.InitializationFailure
            or AIConversationErrorKind.ChatFailure;

    private void OnConversationStateChanged(object? sender, AIConversationStateChangedEventArgs e)
    {
        var snapshot = e.Snapshot;
        RequestText = snapshot.RequestText;
        IsGenerating = snapshot.IsGenerating;
        TempResult = snapshot.TempResult;
        FinalResult = snapshot.FinalResult;
        ProgressTip = MapProgressTip(snapshot.Stage);
        ErrorMessage = MapErrorMessage(snapshot);
        CheckQuickItemsShown();

        if (snapshot.ErrorKind == AIConversationErrorKind.None)
        {
            _notifiedErrorKind = AIConversationErrorKind.None;
            return;
        }

        if (_notifiedErrorKind == snapshot.ErrorKind)
        {
            return;
        }

        _notifiedErrorKind = snapshot.ErrorKind;
        _logger.LogError("AI 请求失败（{Kind}）", snapshot.ErrorKind);
        if (ShouldShowTip(snapshot.ErrorKind))
        {
            this.Get<AppViewModel>().ShowTipCommand.Execute((snapshot.ErrorMessage, InfoType.Error));
        }
    }

    private void CheckQuickItemsShown()
        => IsQuickItemsVisible = HasModel && !IsGenerating && string.IsNullOrEmpty(FinalResult) && string.IsNullOrEmpty(RequestText);
}
