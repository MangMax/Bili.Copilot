// Only OS/player output and account presentation surfaces are adapted here.
using Richasy.BiliKernel.Models.Media;

namespace Richasy.MpvKernel.Core.Models
{
    public sealed class MpvPlayOptions
    {
        public IntPtr WindowHandle { get; set; }
        public double? StartPosition { get; set; }
        public double InitialVolume { get; set; }
        public double InitialSpeed { get; set; }
        public string? UserAgent { get; set; }
        public Dictionary<string, string>? HttpHeaders { get; set; }
        public bool EnableCookies { get; set; }
        public string? MediaName { get; set; }
        public List<string>? AudioTracks { get; set; }
    }
}
namespace Richasy.MpvKernel.Player.Models
{
    // 与生产 MpvMediaSource 形状一致：构造函数四参，Relay 为 init-only 附加属性。
    public sealed class MpvMediaSource(string url, string? id = default, string? title = default, Richasy.MpvKernel.Core.Models.MpvPlayOptions? options = default)
    {
        public string Url { get; } = url;
        public string? Id { get; } = id;
        public string? Title { get; } = title;
        public Richasy.MpvKernel.Core.Models.MpvPlayOptions Options { get; } = options ?? new Richasy.MpvKernel.Core.Models.MpvPlayOptions();
        public MpvRelaySource? Relay { get; init; }
    }

    // 内核中转流描述的最小测试替身：只承载结构化字段，无任何网络行为。
    public sealed class MpvRelaySource
    {
        public MpvRelayAddresses? Video { get; init; }
        public MpvRelayAddresses? Audio { get; init; }
        public IReadOnlyDictionary<string, string>? Headers { get; init; }
    }

    public sealed class MpvRelayAddresses(IReadOnlyList<Richasy.MpvKernel.Relay.RelayUpstream> upstreams, int current = 0)
    {
        public IReadOnlyList<Richasy.MpvKernel.Relay.RelayUpstream> Upstreams { get; } = upstreams;
        public int Current { get; } = current;
    }
}
namespace Richasy.MpvKernel.Player
{
    public interface IMpvMediaSourceResolver
    {
        Task<Models.MpvMediaSource> GetSourceAsync();
        IMpvMediaSourceResolver Clone();
    }
}
namespace BiliCopilot.UI.Toolkits
{
    public static class AppToolkit
    {
        public static string GetPreferCodecId() => "avc";
    }
}
namespace BiliCopilot.UI.ViewModels.Components
{
    public sealed class AccountViewModel
    {
        public AccountProfile MyProfile { get; } = new();
        public CommunityToolkit.Mvvm.Input.RelayCommand UpdateUnreadCommand { get; } = new(() => { });
    }
    public sealed class AccountProfile
    {
        public AccountUser User { get; } = new();
    }
    public sealed class AccountUser { public string Id => "viewer"; }
}
namespace BiliCopilot.UI.ViewModels.Items
{
    public sealed class SourceItemViewModel
    {
        public SourceItemViewModel(PlayerFormatInformation format, object? _) => IsEnabled = !format.NeedVip;

        public bool IsEnabled { get; }
    }
}
namespace BiliCopilot.UI.ViewModels.View
{
    public sealed partial class SettingsPageViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject { }
}

namespace BiliCopilot.UI.ViewModels.Core
{
    /// <summary>
    /// 直播连接器的无 WinUI 替身：只验证关闭时会取消进行中的直播请求。
    /// </summary>
    public sealed class LiveConnectorViewModel
    {
        public CommunityToolkit.Mvvm.Input.IRelayCommand OpenPanelCommand { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
        public bool IsCancelPendingCalled { get; private set; }

        public void CancelPending() => IsCancelPendingCalled = true;

        internal void ApplyPlaybackInfo(BiliCopilot.UI.Resolvers.LiveMediaSourceResolver resolver)
        {
        }
    }

    public sealed partial class PlayerViewModel
    {
        private void StopLiveRecoveryMonitor() { }
        private readonly Microsoft.Extensions.Logging.ILogger<PlayerViewModel> logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<PlayerViewModel>.Instance;
        public string? ErrorMessage { get; set; }
        public string? ErrorActionText { get; set; }
        public bool HasErrorAction { get; set; }
        public bool IsEnd { get; set; }
        public bool IsExtraPanelVisible { get; set; }
        public CommunityToolkit.Mvvm.Input.IRelayCommand BackCommand { get; } = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
        private void CheckBlackBackgroundVisible() { }
        private Task OpenLiveInBrowserAsync() => Task.CompletedTask;
        public bool IsAudioOnly { get; private set; }
        private void UpdateSystemMediaMetadata() { }
        public bool IsConnecting { get; set; }

        /// <summary>测试替身：生产实现由 <c>LiveModePolicy</c> 从媒体快照推导。</summary>
        public bool IsLive { get; set; }

        public LiveConnectorViewModel? Connector { get; set; }
        private double? _continuePosition;
        internal double? ContinuePosition { get => _continuePosition; set => _continuePosition = value; }
        internal bool IsRefreshReload => _isPlaybackRefreshReload;
        internal void SetTerminalPauseTask(Task task) => _liveTerminalPauseDrained = task;
        internal void SetPositionQueueTask(Task task) => _positionChangesDrained = task;
        internal List<Exception> RefreshErrors { get; } = [];
        partial void ReportPlaybackRefreshFailure(Exception exception) => RefreshErrors.Add(exception);
        private BiliCopilot.UI.Resolvers.MediaSourceResolverBase? _sourceResolver;
        internal void SetRefreshResolver(BiliCopilot.UI.Resolvers.MediaSourceResolverBase resolver) => _sourceResolver = resolver;

        /// <summary>#228：模拟 MpvClient.Shutdown——把生死闸门置 dead，之后的命令必须短路。</summary>
        internal void SimulateCoreShutdown() => _playbackCoreGate.MarkDead();

        /// <summary>#228：记录重建入口被调用的次数；生产实现在 PlayerViewModel.CoreRebuild.cs。</summary>
        internal List<bool> CoreRebuildCalls { get; } = [];

        private partial Task RebuildPlaybackCoreAsync()
        {
            CoreRebuildCalls.Add(true);
            return Task.CompletedTask;
        }

        // ---- #227 长暂停 loadfile 恢复的可注入缝 ----
        private BiliCopilot.UI.Models.MediaSnapshot? _snapshot;
        internal void SetSnapshot(BiliCopilot.UI.Models.MediaSnapshot? snapshot) => _snapshot = snapshot;
        private static string DescribeSnapshot(BiliCopilot.UI.Models.MediaSnapshot snapshot)
            => $"video:{snapshot.Video?.Identifier.Id ?? "unknown"}";

        /// <summary>测试替身：生产由 <c>LongPauseSeverMonitor</c> 维护。</summary>
        internal bool IsSeveredByLongPause { get; set; }
        internal double? LongPausePendingResumePosition { get; set; }
        internal void ClearLongPausePendingResume()
        {
            IsSeveredByLongPause = false;
            LongPausePendingResumePosition = null;
        }

        /// <summary>测试替身：记录断流抑制开关。</summary>
        internal int SeverSuppressCount { get; private set; }
        partial void SuppressLongPauseSever() => SeverSuppressCount++;
        partial void UnsuppressLongPauseSever() => SeverSuppressCount--;
    }
}

// MpvError 统一由 MpvMediaDisplayTestAdapters.cs 声明（含 LoadingFailed），此处不再重复定义。
