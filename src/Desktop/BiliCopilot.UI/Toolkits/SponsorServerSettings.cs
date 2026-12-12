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
    /// 读取当前的自定义服务器地址（规范化后的值）；未配置或已迁移清除时返回 <c>null</c>.
    /// 读取过程中发现旧版或损坏的持久化值会立即回写或清除，完成就地迁移.
    /// </summary>
    /// <returns>规范化的自定义服务器地址，未配置时为 <c>null</c>.</returns>
    public static string? ReadCustomServer()
    {
        string? persisted = null;
        try
        {
            persisted = SettingsToolkit.ReadLocalSetting(SettingNames.SponsorBlockCustomServer, string.Empty);
        }
        catch (Exception)
        {
            // 本地设置不可用时使用社区节点.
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
    /// 写入自定义服务器地址；传 <c>null</c> 或空白时删除设置项，使用社区节点.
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

    /// <summary>留空使用社区节点，不加载已停服的旧节点清单。</summary>
    public static SponsorServerOptions ReadOptions() => new(ReadCustomServer(), false);
}
