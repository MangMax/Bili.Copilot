// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Context;
using BiliCopilot.UI.AI.Conversation;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.AI.Prompts;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Richasy.BiliKernel.Models.Media;
using System.Globalization;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class AIViewModel
{
    private Task SummaryVideoAsync(AIQuickItemViewModel prompt)
        => ReviewAsync(AIPromptKind.VideoSummary, prompt);

    private Task EvaluateVideoAsync(AIQuickItemViewModel prompt)
        => ReviewAsync(AIPromptKind.VideoEvaluation, prompt);

    private Task SummaryArticleAsync(AIQuickItemViewModel prompt)
        => ReviewAsync(AIPromptKind.ArticleSummary, prompt);

    private Task EvaluateArticleAsync(AIQuickItemViewModel prompt)
        => ReviewAsync(AIPromptKind.ArticleEvaluation, prompt);

    private Task AskQuestionAsync(string question)
        => ReviewAsync(_articleDetail is null ? AIPromptKind.VideoQuestion : AIPromptKind.ArticleQuestion, question: question);

    private async Task ReviewAsync(AIPromptKind kind, AIQuickItemViewModel? prompt = null, string? question = null)
    {
        if (IsGenerating || IsReviewing || _route is not { } route
            || (prompt is not null && !QuickItems.Any(item => ReferenceEquals(item, prompt))))
        {
            return;
        }

        var source = CaptureSource();
        if (source is null)
        {
            return;
        }

        var version = ++_requestVersion;
        string template;
        try
        {
            template = prompt?.Prompt ?? await _promptTemplates.GetTemplateAsync(kind);
        }
        catch (Exception)
        {
            template = string.Empty;
        }

        if (version != _requestVersion)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(template))
        {
            ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.AIChatPromptError);
            return;
        }

        _pendingPrompt = prompt;
        _pendingRequest = new AIConversationRequest
        {
            Route = route,
            Kind = kind,
            Source = source,
            RequestText = question ?? string.Format(CultureInfo.CurrentCulture, prompt!.RequestTemplate, source.Title),
            Question = question,
            Template = template,
        };
        ReviewText = question is null ? _pendingRequest.RequestText : $"{source.Title}\n{question}";
        ReviewScope = ResourceToolkit.GetLocalizedString(kind switch
        {
            AIPromptKind.VideoQuestion => StringNames.AIChatVideoQuestion,
            AIPromptKind.VideoSummary => StringNames.AIChatVideoSummary,
            AIPromptKind.VideoEvaluation => StringNames.AIChatVideoEvaluation,
            AIPromptKind.ArticleQuestion => StringNames.AIChatArticleQuestion,
            AIPromptKind.ArticleSummary => StringNames.AIChatArticleSummary,
            AIPromptKind.ArticleEvaluation => StringNames.AIChatArticleEvaluation,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        });
        IsReviewing = true;
    }

    [RelayCommand]
    private void DismissReview()
    {
        _requestVersion++;
        _pendingRequest = null;
        _pendingPrompt = null;
        ReviewText = string.Empty;
        ReviewScope = string.Empty;
        IsReviewing = false;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ConfirmConversationAsync()
    {
        if (_pendingRequest is not { Route: not null } request || IsGenerating)
        {
            return;
        }

        VideoTaskRoute? selected;
        try
        {
            selected = await _tasks.GetRouteAsync(localChoice: LocalModel);
        }
        catch (Exception)
        {
            if (ReferenceEquals(_pendingRequest, request))
            {
                DismissReview();
                ShowModel(null, StringNames.AIChatUnavailable);
            }

            return;
        }

        // A refresh, dismissal or source change invalidates the exact prompt the user reviewed.
        if (!ReferenceEquals(_pendingRequest, request))
        {
            return;
        }

        var prompt = _pendingPrompt;
        DismissReview();
        if (request.Route != selected)
        {
            ShowModel(selected);
            ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.AIChatModelChanged);
            return;
        }

        if (CaptureSource() is null)
        {
            return;
        }

        _lastQuestion = request.Question;
        if (request.Question == QuestionDraft)
        {
            QuestionDraft = string.Empty;
        }

        InitOtherPrompts(prompt);
        await _orchestrator.RunAsync(request);
    }

    private AIConversationSource? CaptureSource()
    {
        if (_articleDetail is { } article)
        {
            return new AIConversationSource
            {
                Target = AIContextTarget.Article,
                Id = article.Identifier.Id,
                Title = article.Identifier.Title,
                HtmlContent = article.HtmlContent,
            };
        }

        if (_videoView is null || _videoPart is null || VideoTasks is null || _videoPlayer is null
            || !_videoPlayer.IsSessionCurrent() || _videoPlayer.IsConnecting || _videoPlayer.IsVideoPreview)
        {
            ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.VideoTaskUnavailable);
            return null;
        }

        return new AIConversationSource
        {
            Target = AIContextTarget.Video,
            Id = _videoView.Information.Identifier.Id,
            PartId = _videoPart.Identifier.Id,
            Title = VideoTasks.Input.Title,
            Description = _videoView.Information.GetExtensionIfNotNull<string>(VideoExtensionDataId.Description),
        };
    }
}
