using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using CommunityToolkit.Mvvm.Input;
using Richasy.BiliKernel.Models.Danmaku;
using Richasy.WinUIKernel.Share.Toolkits;
using Richasy.WinUIKernel.Share.ViewModels;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class DanmakuRenderViewModel : ViewModelBase
{
    public DanmakuRenderViewModel()
    {
        Renderer = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuRenderer, DanmakuRendererType.Win2D);
    }

    public void Initialize(IList<DanmakuInformation> danmakus)
    {
        _cachedDanmakus = danmakus;
        ResetData();
        Redraw();
    }

    public IList<DanmakuInformation> GetCachedDanmakus()
        => _cachedDanmakus is null ? [] : _cachedDanmakus;

    /// <summary>
    /// Gets the latest playback position for a newly loaded or replaced renderer.
    /// </summary>
    public int Position => _position;

    /// <summary>
    /// 重置数据.
    /// </summary>
    public void ResetData()
    {
        ResetOptions();
    }

    /// <summary>
    /// 更新进度.
    /// </summary>
    public void UpdatePosition(int position)
    {
        if (IsPaused && position != _position)
        {
            Seek(position);
            return;
        }

        _position = position;
        ProgressChanged?.Invoke(this, position);
    }

    /// <summary>
    /// Reconstructs the target after a seek, independently of ordinary playback progress.
    /// </summary>
    public void Seek(int position)
    {
        _position = position;
        SeekRequested?.Invoke(this, position);
    }

    /// <summary>
    /// 暂停.
    /// </summary>
    public void Pause()
    {
        IsPaused = true;
        PauseDanmaku?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 恢复.
    /// </summary>
    public void Resume()
    {
        IsPaused = false;
        ResumeDanmaku?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 重新绘制.
    /// </summary>
    public void Redraw()
    {
        RequestRedrawDanmaku?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 清除数据.
    /// </summary>
    public void ClearAll()
    {
        ClearDanmaku();
    }

    /// <summary>
    /// 清理弹幕.
    /// </summary>
    public void ClearDanmaku()
    {
        _cachedDanmakus = default;
        RequestClearDanmaku?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 重置样式.
    /// </summary>
    public void ResetStyle()
        => RequestResetStyle?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 添加一条实时弹幕；颜色为 ARGB 打包值，保持本类型与 WinUI 无关以便单元测试.
    /// </summary>
    /// <param name="text">弹幕文本.</param>
    /// <param name="argbColor">ARGB 颜色（0xAARRGGBB），为 <see langword="null"/> 时使用用户配置的颜色.</param>
    public void AddDanmaku(string text, uint? argbColor = null)
        => RequestAddSingleDanmaku?.Invoke(this, (text, argbColor));

    /// <summary>
    /// 重新从设置读取弹幕样式；进入直播房间时调用，保证与视频弹幕使用同一份配置。
    /// </summary>
    public void ReloadOptions() => ResetOptions();

    private void ResetOptions()
    {
        IsShowDanmaku = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsShowDanmaku, true);
        DanmakuOpacity = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuOpacity, 0.8);
        DanmakuFontSize = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuFontSize, 1.2d);
        DanmakuArea = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuArea, 1d);
        DanmakuSpeed = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuSpeed, 1.2d);
        DanmakuFontFamily = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuFontFamily, DefaultFontFamily);
        IsDanmakuBold = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsDanmakuBold, true);
        OutlineSize = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuOutlineSize, 1d);
        IsRollingEnabled = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsRollingDanmakuEnabled, true);
        IsTopEnabled = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsTopDanmakuEnabled, true);
        IsBottomEnabled = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsBottomDanmakuEnabled, true);
        IsDanmakuLimit = true;
        ResetStyle();
    }

    [RelayCommand]
    private async Task ReloadFontsAsync()
    {
        if (Fonts.Count > 0)
        {
            return;
        }

        var fonts = await FontCatalog.GetFontsAsync(this.Get<IFontToolkit>());
        if (Fonts.Count > 0)
        {
            return;
        }

        foreach (var item in fonts)
        {
            Fonts.Add(item);
        }

        var localFont = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuFontFamily, DefaultFontFamily);
        if (!Fonts.Select(p => p.LocalName).Contains(localFont))
        {
            // Preserve a saved family even when enumeration cannot find it.
            // The renderer can apply its normal fallback without rewriting settings.
            Fonts.Add(new SystemFont { LocalName = localFont, EngName = localFont });
        }

        DanmakuFontFamily = localFont;
    }

    partial void OnIsShowDanmakuChanged(bool value)
    {
        if (value)
        {
            Redraw();
        }

        SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.IsShowDanmaku, value);
    }

    partial void OnDanmakuOpacityChanged(double value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuOpacity, value);

    partial void OnDanmakuFontSizeChanged(double value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuFontSize, value);

    partial void OnIsDanmakuBoldChanged(bool value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.IsDanmakuBold, value);

    partial void OnDanmakuAreaChanged(double value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuArea, value);

    partial void OnDanmakuSpeedChanged(double value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuSpeed, value);

    partial void OnDanmakuFontFamilyChanged(string value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuFontFamily, value);

    partial void OnIsTopEnabledChanged(bool value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.IsTopDanmakuEnabled, value);

    partial void OnIsBottomEnabledChanged(bool value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.IsBottomDanmakuEnabled, value);

    partial void OnIsRollingEnabledChanged(bool value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.IsRollingDanmakuEnabled, value);

    partial void OnExtraSpeedChanged(double value)
        => ExtraSpeedChanged?.Invoke(this, EventArgs.Empty);

    partial void OnOutlineSizeChanged(double value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuOutlineSize, value);

    partial void OnRendererChanged(DanmakuRendererType value)
        => SettingsToolkit.WriteLocalSetting(Models.Constants.SettingNames.DanmakuRenderer, value);
}
