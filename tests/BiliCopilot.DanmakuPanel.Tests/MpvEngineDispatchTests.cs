using BiliCopilot.UI.Controls.Danmaku;
using Microsoft.UI.Xaml.Media;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// mpv 引擎分发与样式合成的回归测试：速度组合、引擎切换释放与显隐门控。
/// 面板是生产源码链接件，mpv 渲染器由记录替身注入.
/// </summary>
public class MpvEngineDispatchTests
{
    private sealed class RecordingMpvRenderer : IMpvDanmakuRenderer
    {
        public List<MpvAssDanmakuStyle> Styles { get; } = [];
        public List<bool> Visibility { get; } = [];
        public int SetItemsCalls { get; private set; }
        public int ClearCalls { get; private set; }
        public bool IsDisposed { get; private set; }
        public void SetItems(MpvAssDanmakuItem[] items) => SetItemsCalls++;
        public void NotifyReady(bool refreshGeometry) { }
        public void SetStyle(MpvAssDanmakuStyle style, int delay) => Styles.Add(style);
        public void AddRealtime(MpvAssDanmakuItem item) { }
        public void Invalidate() { }
        public void SetVisible(bool visible) => Visibility.Add(visible);
        public void Clear() => ClearCalls++;
        public System.Threading.Tasks.Task SuspendAsync() => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return default;
        }
    }

    private static (VideoDanmakuPanel Panel, RecordingMpvRenderer Renderer) LoadMpvPanel(double speed)
    {
        var renderer = new RecordingMpvRenderer();
        var overlay = new BiliCopilot.UI.Controls.Core.PlayerOverlay();
        overlay.ViewModel.RendererFactory = () => renderer;
        var panel = new VideoDanmakuPanel();
        VisualTreeHelper.ParentProvider = child => ReferenceEquals(child, panel) ? overlay : null;
        panel.ViewModel.Renderer = Models.Constants.DanmakuRendererType.Mpv;
        panel.ViewModel.DanmakuSpeed = speed;
        panel.Load();
        return (panel, renderer);
    }

    [Fact]
    public void MpvStylePassesRawUserSpeedWithoutRateFolding()
    {
        // ASS 事件在视频时钟域：倍速随视频自然加速，墙钟速率自动等于
        // Win2D 的 userSpeed×rate×100 DIPs/s。若折叠 ×5×rate，mpv 引擎
        // 会比 Win2D 快五倍、2× 倍速下快十倍 —— 切引擎必然跳变.
        try
        {
            var (panel, renderer) = LoadMpvPanel(1.6);
            Assert.NotEmpty(renderer.Styles);
            Assert.All(renderer.Styles, style => Assert.Equal(1.6, style.SpeedScale));
            panel.Unload();
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }

    [Fact]
    public void PlaybackRateChangeDoesNotRebuildMpvStyle()
    {
        // 倍速变化只补偿墙钟渲染器（Win2D 的 ResetSpeed）；字幕轨不需要也不应重建.
        try
        {
            var (panel, renderer) = LoadMpvPanel(1.2);
            var styles = renderer.Styles.Count;
            panel.ViewModel.ExtraSpeed = 2.0;
            panel.ViewModel.RaiseExtraSpeedChanged();
            Assert.Equal(styles, renderer.Styles.Count);
            panel.Unload();
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }

    [Fact]
    public void SwitchingToMpvReleasesXamlRenderer()
    {
        // Win2D→mpv 切换必须释放 XAML 渲染器并清理 RootGrid，
        // 否则两路引擎同屏叠加渲染.
        try
        {
            var overlay = new BiliCopilot.UI.Controls.Core.PlayerOverlay();
            var renderer = new RecordingMpvRenderer();
            overlay.ViewModel.RendererFactory = () => renderer;
            var panel = new VideoDanmakuPanel();
            VisualTreeHelper.ParentProvider = child => ReferenceEquals(child, panel) ? overlay : null;
            panel.Load();
            Assert.NotNull(panel.TestMaster);
            panel.ViewModel.Renderer = Models.Constants.DanmakuRendererType.Mpv;
            Assert.Null(panel.TestMaster);
            Assert.Null(panel.TestCore);
            panel.Unload();
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }

    [Fact]
    public void SwitchingAwayFromMpvDisposesRenderer()
    {
        try
        {
            var (panel, renderer) = LoadMpvPanel(1.0);
            panel.ViewModel.Renderer = Models.Constants.DanmakuRendererType.Win2D;
            panel.DispatcherQueue.Drain();
            Assert.True(renderer.IsDisposed);
            Assert.NotNull(panel.TestMaster);
            panel.Unload();
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }

    [Fact]
    public void HidingAndShowingDanmakuTogglesMpvVisibility()
    {
        try
        {
            var (panel, renderer) = LoadMpvPanel(1.0);
            panel.ViewModel.IsShowDanmaku = false;
            Assert.Contains(false, renderer.Visibility);
            panel.ViewModel.IsShowDanmaku = true;
            Assert.True(renderer.Visibility[^1]);
            panel.Unload();
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }

    [Fact]
    public void UnloadingMpvPanelDisposesRenderer()
    {
        try
        {
            var (panel, renderer) = LoadMpvPanel(1.0);
            panel.Unload();
            Assert.True(renderer.IsDisposed);
        }
        finally
        {
            VisualTreeHelper.ParentProvider = null;
        }
    }
}
