// Copyright (c) Bili Copilot. All rights reserved.

using BBDownT;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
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
        int currentPart = 1)
    {
        _currentTitle = title;
        _cover = cover;
        _author = author;
        _currentUrl = url;
        _currentPartIndex = currentPart;
        Formats = [.. formats];
        Parts = parts is null ? default : [.. parts];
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
        int currentEpisode = 1)
    {
        _currentTitle = title;
        _cover = cover;
        _author = author;
        _currentUrl = epUrl;
        _parentUrl = ssUrl;
        _currentPartIndex = currentEpisode;
        Formats = [.. formats];
        Episodes = episodes is null ? default : [.. episodes];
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
        => DownloadAsync(DownloadKind.Subtitles, _currentUrl, CurrentPage);

    [RelayCommand]
    private Task BatchDownloadAllPartsAsync()
        => BatchDownloadSelectedPartsAsync("ALL");

    [RelayCommand]
    private Task BatchDownloadSelectedPartsAsync(string selection)
        => DownloadAsync(DownloadKind.Video, IsEpisode ? _parentUrl : _currentUrl, selection);

    internal Task PlayLocalVersionAsync(DownloadPlaybackFile file) => _downloadPage.PlayVersionAsync(file);

    internal IReadOnlyList<DownloadPlaybackFile> GetLocalVersions()
        => _downloadPage.FindVersions(VideoId, PartId, EpisodeId);

    private bool IsEpisode => _currentUrl.Contains("/ep", StringComparison.Ordinal);

    private string? CurrentPage => IsEpisode
        ? null
        : _currentPartIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Task DownloadAsync(DownloadKind kind, string url, string? pages = null, PlayerFormatInformation? format = null)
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
            SkipAiSubtitles = SettingsToolkit.ReadLocalSetting(SettingNames.FilterAISubtitle, true),
        };

        return SettingsToolkit.ReadLocalSetting(SettingNames.UseExternalBBDown, false)
            ? RunExternalAsync(request, format?.Description)
            : EnqueueDownloadAsync(request, format?.Description);
    }

    private Task EnqueueDownloadAsync(DownloadRequest request, string? quality)
    {
        request = request with
        {
            WorkingDirectory = Path.Combine(Path.GetFullPath(request.OutputDirectory), ".bbdownt-work", Guid.NewGuid().ToString("N")),
        };
        var engine = _engine;
        var cookies = _cookiesResolver;
        var tokens = _tokenResolver;
        var partControl = new DownloadPartControl(request.WorkingDirectory!);
        var task = _downloadPage.AddTask(_currentTitle, _cover, _author, request,
            DownloadGroupKey ?? (VideoId is { } videoId ? $"av:{videoId}" : null),
            quality, EpisodeIds, DownloadPgcType, (progress, partProgress, cancellationToken) =>
        {
            var authenticated = request with
            {
                PartProgress = partProgress,
                PartControl = partControl,
                Cookie = cookies.GetCookieString(),
                AccessToken = tokens.GetToken()?.AccessToken ?? string.Empty,
            };
            return Task.Run(() => engine.DownloadAsync(authenticated, progress, cancellationToken), cancellationToken);
        });
        task.PartControl = partControl;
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
