// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.AI.Chat;
using BiliCopilot.UI.AI.Conversation;
using BiliCopilot.UI.AI.Context;
using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Logging;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Services.Search;
using BiliCopilot.UI.SponsorBlock;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.Update;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Richasy.AgentKernel;
using Richasy.AgentKernel.Chat;
using Richasy.BiliKernel;
using Richasy.BiliKernel.Authorizers.TV;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Bili.User;
using Richasy.WinUIKernel.AI;
using Richasy.WinUIKernel.Share;
using Richasy.WinUIKernel.Share.Toolkits;
using Richasy.WinUIKernel.Share.ViewModels;
using RichasyKernel;
using Serilog;
using System.Diagnostics.CodeAnalysis;

namespace BiliCopilot.UI;

internal static class GlobalDependencies
{
    /// <summary>
    /// 获取服务提供程序.
    /// </summary>
    public static Kernel Kernel { get; private set; }

    public static void Initialize()
    {
        if (Kernel is not null)
        {
            return;
        }

        Kernel = Kernel.CreateBuilder()
            .AddSerilog()
            .AddDispatcherQueue()
            .AddShareToolkits()
            .AddConfigManager()
            .AddXamlRootProvider()

            .AddSponsorBlockService()
            .AddUpdateViewModel()
            .AddSingleton<AppViewModel>()
            .AddSingleton<SettingsPageViewModel>()
            .AddSingleton<DownloadPageViewModel>()

            .AddOpenAIChatService()
            .AddAzureOpenAIChatService()
            .AddAzureAIChatService()
            .AddXAIChatService()
            .AddZhiPuChatService()
            .AddLingYiChatService()
            .AddAnthropicChatService()
            .AddMoonshotChatService()
            .AddGeminiChatService()
            .AddDeepSeekChatService()
            .AddQwenChatService()
            .AddErnieChatService()
            .AddHunyuanChatService()
            .AddSparkChatService()
            .AddDoubaoChatService()
            .AddSiliconFlowChatService()
            .AddOpenRouterChatService()
            .AddTogetherAIChatService()
            .AddGroqChatService()
            .AddOllamaChatService()
            .AddMistralChatService()
            .AddPerplexityChatService()

            .Build();

        Kernel.InitializeShareKernel(Kernel.Get<ILogger<App>>());
        Kernel.InitializeAIKernel();
    }

    internal static AccountSessionManager Accounts { get; } = new();

    internal static ServiceProvider CreateAccountProvider(AccountCredentials credentials)
    {
        var builder = Kernel.CreateBuilder();
        builder.Services.AddLogging();
        Share<ILoggerFactory>(builder);
        Share<DispatcherQueue>(builder);
        Share<IAppToolkit>(builder);
        Share<ISettingsToolkit>(builder);
        Share<IFileToolkit>(builder);
        Share<IResourceToolkit>(builder);
        Share<IFontToolkit>(builder);
        Share<IChatConfigManager>(builder);
        Share<IXamlRootProvider>(builder);
        Share<AppViewModel>(builder);
        Share<AppUpdateViewModel>(builder);
        Share<SettingsPageViewModel>(builder);
        Share<DownloadPageViewModel>(builder);
        Share<SponsorBlockService>(builder);
        builder.Services.AddSingleton<IBiliTokenResolver>(credentials);
        builder.Services.AddSingleton<IBiliCookiesResolver>(credentials);
        builder.Services.AddSingleton(credentials);
        builder.Services.AddSingleton<TVAuthenticationService>();
        builder.Services.AddSingleton<IAuthenticationService, AccountAuthenticationService>();
        builder.Services.AddSingleton(_ => new BBDownT.DownloadEngine(
            Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "Downloads")));

        builder.AddWinUIQRCodeResolver(static _ => Task.CompletedTask)
            .AddBiliClient()
            .AddBiliAuthenticator()
            .AddMyProfileService()
            .AddUserService()
            .AddRelationshipService()
            .AddViewLaterService()
            .AddViewHistoryService()
            .AddCommentService()
            .AddVideoDiscoveryService()
            .AddLiveDiscoveryService()
            .AddEntertainmentDiscoveryService()
            .AddArticleDiscoveryService()
            .AddArticleOperationService()
            .AddMomentDiscoveryService()
            .AddMomentOperationService()
            .AddMessageService()
            .AddFavoriteService()
            .AddSearchService()
            .AddDanmakuService()
            .AddSubtitleService()
            .AddPlayerService()
            .AddLiveDanmakuService()
            .AddAIConversation()
            .AddSingleton<EmoteModuleViewModel>()
            .AddTransient<CommentMainViewModel>()
            .AddSingleton<PinnerViewModel>()
            .AddSingleton<NavigationViewModel>()
            .AddSingleton<AccountViewModel>()
            .AddVideoCardServices()
            .AddSearchBox()
            .AddSingleton<PopularPageViewModel>()
            .AddSingleton<MomentPageViewModel>()
            .AddSingleton<VideoPartitionPageViewModel>()
            .AddSingleton<LivePartitionPageViewModel>()
            .AddSingleton<ArticlePartitionPageViewModel>()
            .AddSingleton<AnimePageViewModel>()
            .AddSingleton<CinemaPageViewModel>()
            .AddSingleton<FansPageViewModel>()
            .AddSingleton<FollowsPageViewModel>()
            .AddSingleton<SearchPageViewModel>()
            .AddSingleton<ArticleReaderPageViewModel>()
            .AddSingleton<ViewLaterPageViewModel>()
            .AddSingleton<HistoryPageViewModel>()
            .AddSingleton<FavoritesPageViewModel>()
            .AddSingleton<MessagePageViewModel>()
            .AddSingleton<UserSpacePageViewModel>()
            .AddTransient<CollectionDetailPageViewModel>()
            .AddSingleton<PgcDetailPageViewModel>()
            .AddTransient<SubtitleViewModel>()
            .AddTransient<AIViewModel>()
            .AddTransient<UserMomentDetailViewModel>()
            .AddTransient<DownloadViewModel>()
            .AddTransient<VideoMediaSourceResolver>()
            .AddTransient<VideoMediaHistoryResolver>()
            .AddTransient<PgcMediaSourceResolver>()
            .AddTransient<PgcMediaHistoryResolver>()
            .AddTransient<LiveMediaSourceResolver>()
            .AddTransient<LiveMediaHistoryResolver>()
            .AddTransient<PlayerViewModel>()
            .AddTransient<DanmakuSendViewModel>()
            .AddNotificationViewModel();
        return builder.Services.BuildServiceProvider();
    }

    private static void Share<T>(IKernelBuilder builder) where T : class
        => builder.Services.AddSingleton(Kernel.GetRequiredService<T>());

    public static IKernelBuilder AddDispatcherQueue(this IKernelBuilder builder)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        builder.Services.AddSingleton(queue);
        return builder;
    }

    public static IKernelBuilder AddNotificationViewModel(this IKernelBuilder builder)
    {
        builder.Services.AddSingleton<NotificationViewModel>()
            .AddSingleton<INotificationViewModel>(services => services.GetRequiredService<NotificationViewModel>());
        return builder;
    }

    public static IKernelBuilder AddShareToolkits(this IKernelBuilder builder)
    {
        builder.Services.AddSingleton<IAppToolkit, AppToolkit>()
            .AddSingleton<ISettingsToolkit, SettingsToolkit>()
            .AddSingleton<IFileToolkit, FileToolkit>()
            .AddSingleton<IResourceToolkit, ResourceToolkit>()
            .AddSingleton<IFontToolkit, SharedFontToolkit>();
        return builder;
    }

    public static IKernelBuilder AddXamlRootProvider(this IKernelBuilder builder)
    {
        builder.Services.AddSingleton<IXamlRootProvider, XamlRootProvider>();
        return builder;
    }

    public static IKernelBuilder AddSponsorBlockService(this IKernelBuilder builder)
    {
        // 使用工厂注册，避免 DI 尝试注入可选参数中的 HttpClient.
        // 节点注册表带磁盘缓存、全应用共享；服务器选项每次请求时从本地设置读取，
        // 用户在设置页的修改对后续请求立即生效，无需重启.
        builder.Services.AddSingleton(_ => SponsorServerSettings.CreateRegistry());
        builder.Services.AddSingleton(services => new SponsorBlockService(
            serverRegistry: services.GetRequiredService<SponsorServerRegistry>(),
            optionsProvider: SponsorServerSettings.ReadOptions,
            enableAutoServerRefresh: true));
        return builder;
    }

    private static IKernelBuilder AddSearchBox(this IKernelBuilder builder)
    {
        builder.Services
            .AddSingleton<SearchBoxViewModel>()
            .AddSingleton<SearchLinkResolver>()
            .AddSingleton<ISearchLinkNavigator, SearchLinkNavigator>();
        return builder;
    }

    public static IKernelBuilder AddUpdateViewModel(this IKernelBuilder builder)
    {
        builder.Services
            .AddSingleton<AppUpdateService>()
            .AddSingleton<UpdateFetcher>()
            .AddSingleton<UpdateDownloader>()
            .AddSingleton<UpdateInstaller>()
            .AddSingleton<AppUpdateViewModel>();
        return builder;
    }

    public static IKernelBuilder AddConfigManager(this IKernelBuilder builder)
    {
        builder.Services
            .AddSingleton<IChatConfigManager, ChatConfigManager>();
        return builder;
    }

    public static IKernelBuilder AddAIConversation(this IKernelBuilder builder)
    {
        builder.Services.AddSingleton<AIChatSelectionAccessor>();
        builder.Services.AddSingleton<IAIChatConfigSnapshotReader>(sp => new ChatConfigSnapshotReader(
            sp.GetRequiredService<IChatConfigManager>(),
            () => sp.GetRequiredService<AIChatSelectionAccessor>().Current
                ?? throw new InvalidOperationException("尚未选择 AI 服务或模型")));
        builder.Services.AddSingleton<IAIChatModelClient>(
            _ => new AgentKernelChatModelClient(name => Kernel.GetRequiredService<IChatService>(name)));
        builder.Services.AddSingleton<IAIConversationScheduler>(
            sp => new DispatcherQueueConversationScheduler(sp.GetRequiredService<DispatcherQueue>()));
        builder.Services.AddSingleton<IAIPromptTemplateProvider>(
            sp => new FileAIPromptTemplateProvider(sp.GetRequiredService<IFileToolkit>()));
        builder.Services.AddTransient<AIContextCollector>(sp => new AIContextCollector(
            new BiliKernelSubtitleSource(sp.GetRequiredService<ISubtitleService>()),
            new BiliKernelCommentSource(sp.GetRequiredService<ICommentService>())));
        builder.Services.AddTransient<AIChatRequestRunner>(sp => new AIChatRequestRunner(
            sp.GetRequiredService<IAIChatConfigSnapshotReader>(),
            sp.GetRequiredService<IAIChatModelClient>()));
        builder.Services.AddTransient<AIConversationOrchestrator>(sp => new AIConversationOrchestrator(
            sp.GetRequiredService<AIContextCollector>(),
            sp.GetRequiredService<AIChatRequestRunner>(),
            sp.GetRequiredService<IAIConversationScheduler>()));
        return builder;
    }

    private static IKernelBuilder AddVideoCardServices(this IKernelBuilder builder)
    {
        builder.Services.AddSingleton(services => new UserRelationBatcher(
            (ids, token) => services.GetRequiredService<IRelationshipService>().GetRelationshipsAsync(ids, token),
            onError: ex => services.GetRequiredService<ILogger<UserRelationBatcher>>().LogWarning(ex, "Unable to batch publisher relationships.")));
        builder.Services.AddSingleton(services => new VideoCardMetadataProvider((identifier, token) =>
            services.GetRequiredService<IPlayerService>().GetVideoInformationAsync(identifier, token)));
        return builder;
    }

    public static IKernelBuilder AddSingleton<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(this IKernelBuilder kernelBuilder)
        where T : class
    {
        kernelBuilder.Services.AddSingleton<T>();
        return kernelBuilder;
    }

    public static IKernelBuilder AddTransient<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] T>(this IKernelBuilder kernelBuilder)
        where T : class
    {
        kernelBuilder.Services.AddTransient<T>();
        return kernelBuilder;
    }

    public static RichasyKernel.IKernelBuilder AddSerilog(this RichasyKernel.IKernelBuilder builder)
    {
        var loggerPath = Path.Combine(Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path, "Logger");
        if (!Directory.Exists(loggerPath))
        {
            Directory.CreateDirectory(loggerPath);
        }

        AppLogLevelSwitch.Default.Apply(LogLevelSettings.ReadAppLogLevel());

        // Create a logger with current date.
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(AppLogLevelSwitch.Default.LevelSwitch)
            .Filter.ByExcluding(DanmakuConfigurationLogFilter.ShouldExclude)
            .Filter.ByExcluding(logEvent => AppLogLevelFilter.ShouldExclude(logEvent, AppLogLevelSwitch.Default.Current))
            .WriteTo.File(Path.Combine(loggerPath, $"log-{DateTimeOffset.Now:yyyy-MM-dd}.txt"))
            .CreateLogger();

        builder.Services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddSerilog(dispose: true));
        return builder;
    }

    public static T Get<T>(this object ele)
        where T : class
    {
        if (typeof(T) == typeof(AppViewModel) || typeof(T) == typeof(IAppToolkit)
            || typeof(T) == typeof(IFileToolkit) || typeof(T) == typeof(ISettingsToolkit)
            || typeof(T) == typeof(DispatcherQueue)
            || (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(ILogger<>)))
        {
            return Kernel.GetRequiredService<T>();
        }

        var session = AccountSession.Find(ele) ?? Accounts.Current;
        session?.Bind(ele);
        return session?.Get<T>() ?? Kernel.GetRequiredService<T>();
    }
}
