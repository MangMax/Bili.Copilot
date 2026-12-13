// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Conversation;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Models.Article;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// AI 视图模型.
/// </summary>
public sealed partial class AIViewModel
{
    private readonly ILogger<AIViewModel> _logger;
    private readonly AIConversationOrchestrator _orchestrator;
    private readonly IAIPromptTemplateProvider _promptTemplates;
    private readonly VideoTaskService _tasks;
    private VideoTaskRoute? _route;
    private AIConversationRequest? _pendingRequest;
    private AIQuickItemViewModel? _pendingPrompt;
    private int _requestVersion;

    private VideoPlayerView? _videoView;
    private VideoPart? _videoPart;
    private ArticleDetail? _articleDetail;

    private AIQuickItemViewModel? _currentPrompt;
    private string? _lastQuestion;
    private AIConversationErrorKind _notifiedErrorKind;

    [ObservableProperty]
    public partial string ModelIdLabel { get; set; } = ResourceToolkit.GetLocalizedString(StringNames.ModelSwitch);

    [ObservableProperty]
    public partial string EffortLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModelLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModelEndpoint { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ModelNotice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial List<AIQuickItemViewModel> QuickItems { get; set; } = [];

    [ObservableProperty]
    public partial List<AIQuickItemViewModel> MorePrompts { get; set; } = [];

    [ObservableProperty]
    public partial string QuestionDraft { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsReviewing { get; set; }

    [ObservableProperty]
    public partial string ReviewText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReviewScope { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasModel { get; set; }

    [ObservableProperty]
    public partial bool IsQuickItemsVisible { get; set; }

    [ObservableProperty]
    public partial bool IsGenerating { get; set; }

    [ObservableProperty]
    public partial string RequestText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TempResult { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FinalResult { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ProgressTip { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? SourceTitle { get; set; }

    [ObservableProperty]
    public partial string? SourceSubtitle { get; set; }

    [ObservableProperty]
    public partial Uri? SourceCover { get; set; }
}
