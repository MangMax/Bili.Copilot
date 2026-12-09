// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.SponsorBlock;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 空降助手服务器设置的持久化胶水层：纯逻辑迁移规则在
/// <see cref="SponsorServerRegistry.ResolvePersistedCustomServer"/>，这里只负责读写本地设置.
/// </summary>
internal static class SponsorServerSettings
{
    /// <summary>
    /// 创建生产环境的节点注册表：OTA 清单缓存落在应用本地数据目录，
    /// 路径解析失败（例如非打包环境异常）时退化为纯内存注册表.
    /// </summary>
    /// <returns>节点注册表实例.</returns>
    public static SponsorServerRegistry CreateRegistry()
    {
        string? cachePath = null;
        try
        {
            cachePath = System.IO.Path.Combine(
                Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalFolder.Path,
                "SponsorBlock",
                "ota-servers.json");
        }
        catch (Exception ex)
        {
            // 路径不可用时保持内存态，功能不受影响.
            System.Diagnostics.Debug.WriteLine(ex);
        }

        return new SponsorServerRegistry(TimeProvider.System, cachePath);
    }

    /// <summary>
    /// 读取当前的自定义服务器地址（规范化后的值）；未配置或已迁移归并到自动模式时返回 <c>null</c>.
    /// 读取过程中发现旧版或损坏的持久化值会立即回写或清除，完成就地迁移.
    /// </summary>
    /// <returns>规范化的自定义服务器地址，自动模式时为 <c>null</c>.</returns>
    public static string? ReadCustomServer()
    {
        string? persisted = null;
        try
        {
            persisted = SettingsToolkit.ReadLocalSetting(SettingNames.SponsorBlockCustomServer, string.Empty);
        }
        catch (Exception)
        {
            // 本地设置不可用时按自动模式处理，功能保持可用.
            return null;
        }

        var migration = SponsorServerRegistry.ResolvePersistedCustomServer(persisted);
        if (migration.RequiresRewrite)
        {
            try
            {
                if (migration.RewrittenValue is null)
                {
                    SettingsToolkit.DeleteLocalSetting(SettingNames.SponsorBlockCustomServer);
                }
                else
                {
                    SettingsToolkit.WriteLocalSetting(SettingNames.SponsorBlockCustomServer, migration.RewrittenValue);
                }
            }
            catch (Exception ex)
            {
                // 回写失败不影响本次读取结果，下次读取会再次尝试迁移.
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        return migration.EffectiveAddress;
    }

    /// <summary>
    /// 写入自定义服务器地址；传 <c>null</c> 或空白时删除设置项，恢复自动模式.
    /// 调用方应传入已经 <see cref="SponsorServerRegistry.TryNormalizeServerAddress"/> 规范化的值.
    /// </summary>
    /// <param name="normalizedAddress">规范化后的服务器地址.</param>
    public static void WriteCustomServer(string? normalizedAddress)
    {
        if (string.IsNullOrWhiteSpace(normalizedAddress))
        {
            SettingsToolkit.DeleteLocalSetting(SettingNames.SponsorBlockCustomServer);
        }
        else
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.SponsorBlockCustomServer, normalizedAddress);
        }
    }

    /// <summary>
    /// 是否允许在官方 HTTPS 节点之后回退到官方明文 HTTP 镜像（仅只读查询），默认关闭.
    /// </summary>
    public static bool ReadAllowHttpMirror()
    {
        try
        {
            return SettingsToolkit.ReadLocalSetting(SettingNames.SponsorBlockAllowHttpMirror, false);
        }
        catch (Exception)
        {
            // 设置不可用时保持最保守的默认值：不使用明文镜像.
            return false;
        }
    }

    /// <summary>
    /// 写入是否允许只读回退官方 HTTP 镜像.
    /// </summary>
    public static void WriteAllowHttpMirror(bool value)
        => SettingsToolkit.WriteLocalSetting(SettingNames.SponsorBlockAllowHttpMirror, value);

    /// <summary>
    /// 读取当前服务器选项，供 <see cref="SponsorBlockService"/> 每次请求时获取最新配置.
    /// </summary>
    public static SponsorServerOptions ReadOptions()
        => new(ReadCustomServer(), ReadAllowHttpMirror());
}
