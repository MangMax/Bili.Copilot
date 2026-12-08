// Only XAML, services and renderer protocols are adapted. The panel is linked production source.
using System.ComponentModel;
using BiliCopilot.UI.ViewModels.Core;
namespace Microsoft.UI.Xaml
{
    public class RoutedEventArgs : EventArgs { }
    public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);
    public class SizeChangedEventArgs : EventArgs { }
    public delegate void SizeChangedEventHandler(object sender, SizeChangedEventArgs e);
    public enum Visibility { Visible, Collapsed }
    public sealed class XamlRoot { public bool IsHostVisible => true; public double RasterizationScale => 1; }
}
namespace Microsoft.UI.Xaml.Media
{
    public static class VisualTreeHelper
    {
        // Tests opt into a fake overlay parent; the default null walk matches production
        // panels that never reach an overlay (no mpv host).
        public static Func<object, object?>? ParentProvider;
        public static object? GetParent(object child) => ParentProvider?.Invoke(child);
    }
}
namespace Microsoft.UI { public static class Colors { public static object Gray => "gray"; public static object White => "white"; } }
namespace Windows.UI { public record struct Color(string Value) { public byte A, R, G, B; public static Color FromArgb(byte a, byte r, byte g, byte b) => new($"#{a:x2}{r:x2}{g:x2}{b:x2}") { A = a, R = r, G = g, B = b }; } }
namespace Microsoft.UI.Dispatching
{
    public enum DispatcherQueuePriority { Low }
    public sealed class DispatcherQueue
    {
        readonly System.Collections.Concurrent.ConcurrentQueue<Action> pending = new();
        readonly int ownerThread = Environment.CurrentManagedThreadId;
        public bool HasThreadAccess => Environment.CurrentManagedThreadId == ownerThread;
        public bool TryEnqueue(DispatcherQueuePriority p, Action a) { pending.Enqueue(a); return true; }
        public void Drain() { while (pending.TryDequeue(out var a)) a(); }
    }
}
namespace Microsoft.Extensions.Logging
{
    public static class TestLogs { public static readonly List<Exception> Errors = []; }
    public sealed class TestLogger<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> formatter) { if (error != null) TestLogs.Errors.Add(error); }
    }
}
namespace BiliCopilot.UI.Models.Constants { public enum DanmakuRendererType { DirectX, Win2D, Mpv } public enum DanmakuLocation { Scroll } public enum SettingNames { DanmakuLocation, DanmakuColor, IsDanmakuStandardSize } }
namespace BiliCopilot.UI.Toolkits
{
    public static class TestServices { public static T Get<T>(this object owner) => (T)Activator.CreateInstance(typeof(Microsoft.Extensions.Logging.TestLogger<>).MakeGenericType(typeof(T).GenericTypeArguments))!; }
    public static class SettingsToolkit { public static T ReadLocalSetting<T>(Models.Constants.SettingNames key, T value) => value; }
    public static class AppToolkit { public static Windows.UI.Color HexToColor(string s) => new(s); }
}
namespace Richasy.Danmaku.Enums { public enum DanmakuMode { Scroll, Rolling, Top, Bottom, ReverseRolling, Advanced, Unknown } }
namespace Richasy.Danmaku.Models
{
    public sealed class DanmakuItem
    {
        public uint StartMs; public Enums.DanmakuMode Mode; public int BaseFontSize; public string? Text; public bool HasOutline, HasBorder;
        public Windows.UI.Color TextColor;
        public double StartX, StartY, EndX, EndY, RotateZ, RotateY;
        public byte StartAlpha, EndAlpha; public ulong DurationMs, TranslationDurationMs, TranslationDelayMs;
        public bool KeepDefinedFontSize; public string? FontFamilyName;
    }
}
namespace Richasy.BiliKernel.Models { public static class BilibiliDanmakuParser { public static List<Richasy.Danmaku.Models.DanmakuItem> GetDanmakuList(System.Collections.Generic.IEnumerable<int> list, bool b) => []; } }
namespace Richasy.Danmaku
{
    public class DanmakuConfiguration { public static DanmakuConfiguration CreateDefault() => new(); public double TextOpacity, FontSizeScale, OutlineSize; public float RollingAreaRatio, RollingSpeedBase; public string? FontFamilyName; public bool IsTextBold; }
    public class RendererProtocol
    {
        public Exception? WorkerFailure { get; set; }
        public Exception? NextFailure; public Exception? CloseFailure; public bool PublishFailure; public int Calls, Closes; public Action? BeforeCall; public Action? BeforeClose;
        protected void Call() { Calls++; BeforeCall?.Invoke(); if (WorkerFailure is { } f) throw new InvalidOperationException("terminal", f); if (NextFailure is { } e) { NextFailure = null; if (PublishFailure) WorkerFailure = e; throw e; } }
        public void Close() { Closes++; BeforeClose?.Invoke(); if (CloseFailure is { } e) throw e; }
        public void Dispose() => Close(); public void Clear() => Call(); public void Stop() => Call(); public void Pause() => Call(); public void Resume() => Call(); public List<uint> SeekRequests { get; } = []; public void Seek(uint t) { Call(); SeekRequests.Add(t); } public void UpdateTime(uint t) => Call();
        public void AddRealtimeDanmaku(Models.DanmakuItem item, bool b) => Call(); public void SetDanmakuList(List<Models.DanmakuItem> items) => Call(); public void SetDanmakuEnabledType(bool a, bool b, bool c) => Call(); public void UpdateConfiguration(DanmakuConfiguration c) => Call();
        public void SetRollingDensity(int v) => Call();
        public void SetOpacity(double v) => Call();
        public void SetBorderColor(object v) => Call();
        public void SetRollingAreaRatio(int v) => Call();
        public void SetDanmakuFontSizeOffset(double v) => Call();
        public void SetFontFamilyName(string v) => Call();
        public void SetIsTextBold(bool v) => Call();
        public void SetOutlineSize(double v) => Call();
        public void SetRollingSpeed(double v) => Call();

    }
    public sealed class DanmakuRenderer : RendererProtocol { public DanmakuRenderer(object grid, object logger) { } }
}
namespace Richasy.Danmaku.Legacy { public sealed class DanmakuFrostMaster : Richasy.Danmaku.RendererProtocol { public DanmakuFrostMaster(object grid) { } } }
namespace BiliCopilot.UI.ViewModels.Core
{
    // Host double: the harness never walks the visual tree into an overlay, so these
    // members exist only to satisfy the panel's compile-time references.
    public sealed class PlayerViewModel
    {
        public event EventHandler? MpvDanmakuHostReady;
        public event EventHandler? MpvDanmakuHostStateChanged;
        internal Func<Controls.Danmaku.IMpvDanmakuRenderer?>? RendererFactory { get; set; }
        public long MpvDanmakuClientVersion => 1;
        public bool MpvDanmakuWindowVisible => true;
        public double MpvDanmakuPosition => 0;
        public bool IsDanmakuEnabled => true;
        internal Controls.Danmaku.IMpvDanmakuRenderer? CreateMpvDanmakuRenderer() => RendererFactory?.Invoke();
        public void RaiseHostReady() => MpvDanmakuHostReady?.Invoke(this, EventArgs.Empty);
        public void RaiseHostState() => MpvDanmakuHostStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class DanmakuRenderViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        Models.Constants.DanmakuRendererType renderer = Models.Constants.DanmakuRendererType.Win2D;
        public Models.Constants.DanmakuRendererType Renderer { get => renderer; set { if (renderer == value) return; renderer = value; PropertyChanged?.Invoke(this, new(nameof(Renderer))); } }
        bool visible = true; public bool IsShowDanmaku { get => visible; set { visible = value; PropertyChanged?.Invoke(this, new(nameof(IsShowDanmaku))); if (value) Redraw(); } }
        public bool IsPaused, IsDanmakuBold, IsRollingEnabled, IsTopEnabled, IsBottomEnabled, IsDanmakuLimit = true; public double DanmakuOpacity, DanmakuArea, DanmakuFontSize, OutlineSize, DanmakuSpeed, ExtraSpeed; public string DanmakuFontFamily = "test"; public int Position; public List<int> GetCachedDanmakus() => [];
        public event EventHandler? RequestClearDanmaku, PauseDanmaku, ResumeDanmaku, RequestResetStyle, ExtraSpeedChanged, RequestRedrawDanmaku;
        public event EventHandler<int>? ProgressChanged, SeekRequested; public event EventHandler<(string Text, uint? ArgbColor)>? RequestAddSingleDanmaku;
        public void Progress(int p) { Position = p; ProgressChanged?.Invoke(this, p); }
        public void Seek(int p) { Position = p; SeekRequested?.Invoke(this, p); }
        public void Redraw() => RequestRedrawDanmaku?.Invoke(this, EventArgs.Empty);
        public void RaiseExtraSpeedChanged() => ExtraSpeedChanged?.Invoke(this, EventArgs.Empty);
        public void OtherInputs() { PauseDanmaku?.Invoke(this, EventArgs.Empty); ResumeDanmaku?.Invoke(this, EventArgs.Empty); RequestResetStyle?.Invoke(this, EventArgs.Empty); ExtraSpeedChanged?.Invoke(this, EventArgs.Empty); RequestAddSingleDanmaku?.Invoke(this, ("text", null)); RequestClearDanmaku?.Invoke(this, EventArgs.Empty); }
    }
}
namespace BiliCopilot.UI.Controls.Danmaku
{
}
namespace BiliCopilot.UI.Controls.Core
{
    public sealed class PlayerOverlay
    {
        public ViewModels.Core.PlayerViewModel ViewModel { get; } = new();
    }
}
namespace BiliCopilot.UI.Controls.Danmaku
{
    public abstract class DanmakuControlBase
    {
        public event RoutedEventHandler? Loaded, Unloaded;
        public event SizeChangedEventHandler? SizeChanged { add { } remove { } }
        public bool IsLoaded { get; private set; }
        public double ActualWidth => 800;
        public double ActualHeight => 450;
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public XamlRoot? XamlRoot { get; } = new();
        public Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new(); public DanmakuRenderViewModel ViewModel { get; private set; } = new();
        protected virtual void OnViewModelChanged(DanmakuRenderViewModel? oldValue, DanmakuRenderViewModel? newValue) { }
        public void SetViewModel(DanmakuRenderViewModel vm) { var old = ViewModel; ViewModel = vm; OnViewModelChanged(old, vm); }
        public void Load() { IsLoaded = true; Loaded?.Invoke(this, new()); DispatcherQueue.Drain(); }
        public void Unload() { IsLoaded = false; Unloaded?.Invoke(this, new()); }
    }
    public sealed partial class VideoDanmakuPanel
    {
        public sealed class TestGrid { public List<object> Children { get; } = []; }
        TestGrid RootGrid { get; } = new(); void InitializeComponent() { }
        public Richasy.Danmaku.DanmakuRenderer? TestCore => _danmakuRenderer;
        public Richasy.Danmaku.Legacy.DanmakuFrostMaster? TestMaster => _danmakuMaster;
    }
}
