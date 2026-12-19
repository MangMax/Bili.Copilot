// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.ViewModels;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 下载视图模型.
/// </summary>
public sealed partial class DownloadViewModel : ViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadViewModel"/> class.
    /// </summary>
    public DownloadViewModel(
        ILogger<DownloadViewModel> logger,
        IBiliTokenResolver tokenResolver,
        IBiliCookiesResolver cookiesResolver,
        DownloadEngine engine,
        DownloadPageViewModel downloadPage)
    {
        _logger = logger;
        _tokenResolver = tokenResolver;
        _cookiesResolver = cookiesResolver;
        _engine = engine;
        _downloadPage = downloadPage;
        _ffmpegPath = this.Get<AppViewModel>().FFmpegPath;
        var localDownloadFolder = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DownloadFolder, string.Empty);
        _downloadPath = string.IsNullOrEmpty(localDownloadFolder) || !Directory.Exists(localDownloadFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Bili Downloads")
            : localDownloadFolder;
        if (!Directory.Exists(_downloadPath))
        {
            Directory.CreateDirectory(_downloadPath);
        }

    }

    /// <summary>
    /// 初始化基础数据.
    /// </summary>
    public void InitializeMetas(
        string url,
        string title,
        Uri? cover,
        string? author,
        IReadOnlyCollection<PlayerFormatInformation> formats,
        IReadOnlyCollection<VideoPart>? parts = default,
        int currentPart = 1,
        DashMediaInformation? playbackInfo = default)
    {
        _currentTitle = title;
        _cover = cover;
        _author = author;
        _currentUrl = url;
        _currentPartIndex = currentPart;
        Formats = [.. formats];
        Parts = parts is null ? default : [.. parts];
        PlaybackInfo = playbackInfo;
        CurrentDownload = _downloadPage.FindActiveDownload(url);
        MetaInitialized?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 初始化基础数据.
    /// </summary>
    public void InitializeMetas(
        string epUrl,
        string ssUrl,
        string title,
        Uri? cover,
        string? author,
        IReadOnlyCollection<PlayerFormatInformation> formats,
        IReadOnlyCollection<EpisodeInformation>? episodes = default,
        int currentEpisode = 1,
        DashMediaInformation? playbackInfo = default)
    {
        _currentTitle = title;
        _cover = cover;
        _author = author;
        _currentUrl = epUrl;
        _parentUrl = ssUrl;
        _currentPartIndex = currentEpisode;
        Formats = [.. formats];
        Episodes = episodes is null ? default : [.. episodes];
        PlaybackInfo = playbackInfo;
        CurrentDownload = _downloadPage.FindActiveDownload(epUrl, ssUrl);
        MetaInitialized?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 清除数据.
    /// </summary>
    public void Clear()
    {
        _currentTitle = string.Empty;
        _cover = null;
        _author = null;
        CurrentDownload = null;
        _currentUrl = string.Empty;
        _parentUrl = string.Empty;
        _currentPartIndex = 0;
        Formats = null;
        Parts = null;
        Episodes = null;
        PlaybackInfo = null;
        Collection = null;
        DownloadGroupKey = null;
        DownloadPgcType = null;
        EpisodeIds = null;
        EpisodeId = null;
        VideoId = null;
        PartId = null;
    }

    [RelayCommand]
    private Task DownloadWithFormatAsync(PlayerFormatInformation format)
        => DownloadAsync(DownloadKind.Video, _currentUrl, CurrentPage, format);

    [RelayCommand]
    private Task DownloadCoverAsync()
        => DownloadAsync(DownloadKind.Cover, _currentUrl, CurrentPage);

    [RelayCommand]
    private Task DownloadDanmakuAsync()
        => DownloadAsync(DownloadKind.Danmaku, _currentUrl, CurrentPage);

    [RelayCommand]
    private Task DownloadAudioOnlyAsync()
        => DownloadAsync(DownloadKind.Audio, _currentUrl, CurrentPage);

    [RelayCommand]
    private Task DownloadSubtitleAsync()
        => DownloadSubtitleCoreAsync(null);

    /// <summary>
    /// 字幕下载入口，返回预检结论供界面决定是否弹出确认框.
    /// </summary>
    internal async Task<SubtitleAvailabilityCheck.Result> DownloadSubtitleCoreAsync(XamlRoot? xamlRoot)
    {
        var skipAi = SettingsToolkit.ReadLocalSetting(SettingNames.FilterAISubtitle, true);
        var probe = await ProbeSubtitlesAsync();
        var result = SubtitleAvailabilityCheck.Evaluate(probe, skipAi);
        switch (result)
        {
            case SubtitleAvailabilityCheck.Result.NoSubtitles:
                ShowDownloadTip(StringNames.DownloadSubtitleNone, InfoType.Warning);
                return result;
            case SubtitleAvailabilityCheck.Result.OnlyAiFiltered:
                if (xamlRoot is null || await ConfirmAiSubtitleDownloadAsync(xamlRoot))
                {
                    await DownloadAsync(DownloadKind.Subtitles, _currentUrl, CurrentPage, skipAi: false);
                }

                return result;
            default:
                await DownloadAsync(DownloadKind.Subtitles, _currentUrl, CurrentPage);
                return result;
        }
    }

    /// <summary>
    /// 查询当前分P的字幕元数据；失败返回 <c>null</c>，表示不做预检判断.
    /// </summary>
    private async Task<IReadOnlyList<(string LanguageName, string Url, bool IsAI)>?> ProbeSubtitlesAsync()
    {
        if (string.IsNullOrEmpty(VideoId) || string.IsNullOrEmpty(PartId))
        {
            return null;
        }

        try
        {
            var metas = await this.Get<ISubtitleService>().GetSubtitleMetasAsync(VideoId, PartId);
            return metas.Select(meta => (meta.LanguageName, meta.Url, meta.IsAI)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("字幕预检失败，跳过预检直接下载 ({ErrorType}).", ex.GetType().Name);
            return null;
        }
    }

    private static async Task<bool> ConfirmAiSubtitleDownloadAsync(XamlRoot xamlRoot)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = ResourceToolkit.GetLocalizedString(StringNames.DownloadSubtitle),
            Content = ResourceToolkit.GetLocalizedString(StringNames.DownloadSubtitleOnlyAi),
            PrimaryButtonText = ResourceToolkit.GetLocalizedString(StringNames.DownloadSubtitleAnyway),
            CloseButtonText = ResourceToolkit.GetLocalizedString(StringNames.Cancel),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    [RelayCommand]
    private Task BatchDownloadAllPartsAsync()
        => BatchDownloadSelectedPartsAsync("ALL");

    [RelayCommand]
    private Task BatchDownloadSelectedPartsAsync(string selection)
        => BatchDownloadWithFormatAsync((selection, null));

    /// <summary>
    /// 批量下载选中的分P/选集，可指定清晰度（<c>null</c> 为自动最高可用）.
    /// </summary>
    internal Task BatchDownloadWithFormatAsync((string Selection, PlayerFormatInformation? Format) choice)
        => DownloadAsync(DownloadKind.Video, IsEpisode ? _parentUrl : _currentUrl, choice.Selection, choice.Format);

    internal Task PlayLocalVersionAsync(DownloadPlaybackFile file) => _downloadPage.PlayVersionAsync(file);

    internal IReadOnlyList<DownloadPlaybackFile> GetLocalVersions()
        => _downloadPage.FindVersions(VideoId, PartId, EpisodeId);

    /// <summary>
    /// 指定分P（按 cid）在本地是否已有下载完成的视频版本.
    /// </summary>
    public bool IsPartDownloaded(string partId)
        => VideoId is { } videoId && _downloadPage.FindVersions(videoId, partId, null).Count > 0;

    /// <summary>
    /// 指定选集（按 epid）在本地是否已有下载完成的视频版本.
    /// </summary>
    public bool IsEpisodeDownloaded(string episodeId)
        => _downloadPage.FindVersions(null, null, episodeId).Count > 0;

    /// <summary>
    /// 估算指定清晰度的视频成品大小（字节），缺少码率信息时为 <c>null</c>.
    /// 老片源的转码码率经常倒挂（低清晰度文件反而更大），把不自洽的数字摆出来
    /// 只会让用户怀疑整列数据的可靠性，因此一旦检测到倒挂或重复，全部清晰度都不显示体积.
    /// </summary>
    public long? EstimateVideoBytes(PlayerFormatInformation format)
    {
        if (!IsSizeEstimationConsistent())
        {
            return null;
        }

        return DownloadSizeEstimator.EstimateVideoBytes(PlaybackInfo, format.Quality, AppToolkit.GetPreferCodecId());
    }

    /// <summary>
    /// 体积估算是否随清晰度单调：任一相邻清晰度出现倒挂或同值，整列数字都不可信.
    /// 估算失败的清晰度不参与判定（反正本来就不显示数字）.
    /// </summary>
    internal bool IsSizeEstimationConsistent()
    {
        if (Formats is null)
        {
            return true;
        }

        long? previous = null;
        foreach (var item in Formats.OrderByDescending(item => item.Quality))
        {
            var size = DownloadSizeEstimator.EstimateVideoBytes(PlaybackInfo, item.Quality, AppToolkit.GetPreferCodecId());
            if (size is null)
            {
                continue;
            }

            if (previous is { } before && size >= before)
            {
                return false;
            }

            previous = size;
        }

        return true;
    }

    /// <summary>
    /// 从本次打开菜单的快照中匹配该清晰度的本地文件.
    /// </summary>
    internal static DownloadPlaybackFile? FindLocalVersion(IReadOnlyList<DownloadPlaybackFile> versions, PlayerFormatInformation format)
        => BBDownT.Core.Config.qualitys.TryGetValue(
            format.Quality.ToString(System.Globalization.CultureInfo.InvariantCulture), out var qualityLabel)
            ? versions.FirstOrDefault(version => version.Quality is not null && string.Equals(version.Quality, qualityLabel, StringComparison.Ordinal))
            : null;

    /// <summary>
    /// 估算指定清晰度在自定义总时长下的成品大小（字节），用于多分P批量汇总；
    /// 码率沿用当前集的信息，属于近似值.
    /// </summary>
    public long? EstimateVideoBytes(PlayerFormatInformation format, double durationSeconds)
        => DownloadSizeEstimator.EstimateVideoBytes(PlaybackInfo, format.Quality, AppToolkit.GetPreferCodecId(), durationSeconds);

    /// <summary>
    /// 该清晰度是否需要大会员且当前用户不是大会员.
    /// </summary>
    public bool IsVipLocked(PlayerFormatInformation format)
        => format.NeedVip && this.Get<AccountViewModel>().MyProfile?.IsVip != true;

    /// <summary>
    /// 该清晰度是否需要登录且当前用户未登录.
    /// </summary>
    public bool IsLoginLocked(PlayerFormatInformation format)
        => format.NeedLogin && _tokenResolver.GetToken() is not { UserId: > 0 };

    private bool IsEpisode => _currentUrl.Contains("/ep", StringComparison.Ordinal);

    private string? CurrentPage => IsEpisode
        ? null
        : _currentPartIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Task DownloadAsync(DownloadKind kind, string url, string? pages = null, PlayerFormatInformation? format = null, bool? skipAi = null)
    {
        var preferCodec = SettingsToolkit.ReadLocalSetting(SettingNames.PreferCodec, PreferCodecType.H264);
        var request = new DownloadRequest(url, _downloadPath, _ffmpegPath)
        {
            UserAgent = VideoUserAgent,
            Encoding = preferCodec switch
            {
                PreferCodecType.H264 => "avc",
                PreferCodecType.H265 => "hevc",
                _ => "av1",
            },
            RequiredQuality = format?.Quality.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Pages = pages,
            Kind = kind,
            IncludeDanmaku = kind == DownloadKind.Video && SettingsToolkit.ReadLocalSetting(SettingNames.DownloadWithDanmaku, false),
            SkipAiSubtitles = skipAi ?? SettingsToolkit.ReadLocalSetting(SettingNames.FilterAISubtitle, true),
        };

        return SettingsToolkit.ReadLocalSetting(SettingNames.UseExternalBBDown, false)
            ? RunExternalAsync(request, format?.Description)
            : EnqueueDownloadAsync(request, format?.Description);
    }

    private Task EnqueueDownloadAsync(DownloadRequest request, string? quality)
    {
        request = request with
        {
            NamingProfile = DownloadNamingSettings.ReadProfile(),
            CollectionTitle = Collection?.Title,
            CollectionId = Collection?.Id,
            CollectionIndex = Collection?.Index,
            IsMovie = DownloadPgcType == Richasy.BiliKernel.Models.EntertainmentType.Movie,
            WorkingDirectory = Path.Combine(Path.GetFullPath(request.OutputDirectory), ".bbdownt-work", Guid.NewGuid().ToString("N")),
        };
        var engine = _engine;
        var cookies = _cookiesResolver;
        var tokens = _tokenResolver;
        var partControl = new DownloadPartControl(request.WorkingDirectory!);
        // 先声明再赋值：排队位次回调需要在运行委托里引用任务自身.
        DownloadTaskViewModel task = null!;
        task = _downloadPage.AddTask(_currentTitle, _cover, _author, request,
            DownloadGroupKey ?? (VideoId is { } videoId ? $"av:{videoId}" : null),
            quality, EpisodeIds, DownloadPgcType, engine, (progress, partProgress, cancellationToken) =>
        {
            var authenticated = request with
            {
                PartProgress = partProgress,
                PartControl = partControl,
                Cookie = cookies.GetCookieString(),
                AccessToken = tokens.GetToken()?.AccessToken ?? string.Empty,
                QueuePositionChanged = task.ReportQueuePosition,
            };
            return Task.Run(() => engine.DownloadAsync(authenticated, progress, cancellationToken), cancellationToken);
        });
        task.PartControl = partControl;
        // 与选集对话框使用同一索引，排队后切换视频也不会改变任务的时长。
        if (request.Kind == DownloadKind.Video && request.Pages is not null)
        {
            if (!IsEpisode && Parts is { } parts)
            {
                foreach (var part in parts)
                    task.PartDurations[part.Index] = part.Duration;
            }
            else if (IsEpisode && Episodes is { } episodes)
            {
                for (var i = 0; i < episodes.Count; i++)
                    task.PartDurations[i + 1] = episodes[i].Duration ?? 0;
            }
        }

        CurrentDownload = task;
        NotifyQueued?.Invoke(ResourceToolkit.GetLocalizedString(StringNames.DownloadTaskQueued));
        return task.RunAsync();
    }

    private DownloadRequest WithCredentials(DownloadRequest request)
        => request with
        {
            Cookie = _cookiesResolver.GetCookieString(),
            AccessToken = _tokenResolver.GetToken()?.AccessToken ?? string.Empty,
        };

    private async Task RunExternalAsync(DownloadRequest request, string? quality)
    {
        if (!SettingsToolkit.ReadLocalSetting(SettingNames.WithoutCredentialWhenGenDownloadCommand, false))
        {
            request = WithCredentials(request);
        }

        var args = new List<string> { "-e", request.Encoding!, "--work-dir", request.OutputDirectory, "-ua", request.UserAgent };
        if (!string.IsNullOrEmpty(request.Cookie))
        {
            args.Add("--cookie");
            args.Add(request.Cookie);
        }

        if (!string.IsNullOrEmpty(request.AccessToken))
        {
            args.Add("-token");
            args.Add(request.AccessToken);
        }

        if (quality is not null)
        {
            args.Add("-q");
            args.Add(quality);
        }

        if (request.Pages is not null)
        {
            args.Add("--select-page");
            args.Add(request.Pages);
        }

        switch (request.Kind)
        {
            case DownloadKind.Cover:
                args.Add("--cover-only");
                break;
            case DownloadKind.Danmaku:
                args.Add("--danmaku-only");
                break;
            case DownloadKind.Audio:
                args.Add("--audio-only");
                break;
            case DownloadKind.Subtitles:
                args.Add("--sub-only");
                if (!request.SkipAiSubtitles)
                {
                    args.Add("--skip-ai");
                    args.Add("False");
                }

                break;
        }

        if (request.IncludeDanmaku)
        {
            args.Add("-dd");
        }

        args.Add(request.Url);
        if (SettingsToolkit.ReadLocalSetting(SettingNames.OnlyCopyCommandWhenDownload, false))
        {
            var command = "BBDown " + string.Join(" ", args.Select(value => value.StartsWith('-') ? value : $"\"{value}\""));
            var data = new DataPackage();
            data.SetText(command);
            Clipboard.SetContent(data);
            ShowDownloadTip(StringNames.Copied, InfoType.Success);
            return;
        }

        _downloadPage.ChangeActiveDownloadCount(1);
        try
        {
            var startInfo = new ProcessStartInfo("BBDown");
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            var exitCode = await DownloadProcessRunner.RunAsync(new Process { StartInfo = startInfo });
            if (exitCode != 0)
            {
                _logger.LogWarning("Download process exited with code {ExitCode}.", exitCode);
                ShowDownloadTip(StringNames.DownloadFailed, InfoType.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError("Download process failed ({ErrorType}).", ex.GetType().Name);
            ShowDownloadTip(StringNames.DownloadFailed, InfoType.Error);
        }
        finally
        {
            _downloadPage.ChangeActiveDownloadCount(-1);
        }
    }

    private void ShowDownloadTip(StringNames message, InfoType type)
        => this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(message), type));
}
