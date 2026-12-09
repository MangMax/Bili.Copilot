// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Resolvers;
using Richasy.WinUIKernel.Share.Toolkits;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// Settings toolkit.
/// </summary>
internal sealed class SettingsToolkit : SharedSettingsToolkit
{
    private Microsoft.Windows.Storage.ApplicationDataContainer _settingContainer;

    private static readonly Lazy<CompactOverlayRatioPreference> _compactOverlayRatio = new(() => new(
        () => ReadLocalSetting(SettingNames.AutoCompactOverlayRatio, true),
        value => WriteLocalSetting(SettingNames.AutoCompactOverlayRatio, value)));

    private static readonly object _mpvProfileMigrationLock = new();

    internal static CompactOverlayRatioPreference CompactOverlayRatio => _compactOverlayRatio.Value;

    /// <summary>
    /// 读取 mpv 内置配置档位。
    /// 旧版本默认写入“高质量”并不代表用户手动选择过，一次性迁移为“自动”；
    /// 手动选过“快速”的用户保持不变.
    /// </summary>
    internal static MpvBuiltInProfile ReadMpvBuiltInProfile()
    {
        lock (_mpvProfileMigrationLock)
        {
            var profile = ReadLocalSetting(SettingNames.MpvBuiltInProfile, MpvBuiltInProfile.Auto);
            if (!ReadLocalSetting(SettingNames.MpvBuiltInProfileAutoMigrated, false))
            {
                var migrated = MpvRenderProfilePolicy.MigrateLegacyProfile(profile);
                if (migrated != profile)
                {
                    profile = migrated;
                    WriteLocalSetting(SettingNames.MpvBuiltInProfile, profile);
                }

                WriteLocalSetting(SettingNames.MpvBuiltInProfileAutoMigrated, true);
            }

            return profile;
        }
    }

    /// <summary>
    /// Read local setting.
    /// </summary>
    /// <typeparam name="T">Type of read value.</typeparam>
    /// <param name="settingName">Setting name.</param>
    /// <param name="defaultValue">Default value provided when the setting does not exist.</param>
    /// <returns>Setting value obtained.</returns>
    public static T ReadLocalSetting<T>(SettingNames settingName, T defaultValue)
        => GlobalDependencies.Kernel.GetRequiredService<ISettingsToolkit>().ReadLocalSetting(settingName.ToString(), defaultValue);

    /// <summary>
    /// Write local setting.
    /// </summary>
    /// <typeparam name="T">Type of written value.</typeparam>
    /// <param name="settingName">Setting name.</param>
    /// <param name="value">Setting value.</param>
    public static void WriteLocalSetting<T>(SettingNames settingName, T value)
        => GlobalDependencies.Kernel.GetRequiredService<ISettingsToolkit>().WriteLocalSetting(settingName.ToString(), value);

    /// <summary>
    /// Read an integer local setting stored as text.
    /// </summary>
    /// <remarks>
    /// NativeAOT 打包下把 int 装箱写入/读出 ApplicationData 属性存储会在 ABI 边界崩溃（E_NOINTERFACE），
    /// 见 issue #248。整数型设置统一按字符串存取；存量为属性存储 int 的值读取时先做数值解析兼容.
    /// </remarks>
    /// <param name="settingName">Setting name.</param>
    /// <param name="defaultValue">Default value provided when the setting does not exist.</param>
    /// <returns>Setting value obtained.</returns>
    public static int ReadLocalInt32(SettingNames settingName, int defaultValue)
    {
        if (IsSettingKeyExist(settingName))
        {
            try
            {
                var raw = GlobalDependencies.Kernel.GetRequiredService<ISettingsToolkit>().ReadLocalSetting(settingName.ToString(), string.Empty);
                if (int.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                {
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                // 读出的存量值若已损坏，按默认值继续，不阻断初始化.
                System.Diagnostics.Debug.WriteLine(ex);
            }

            return defaultValue;
        }

        WriteLocalInt32(settingName, defaultValue);
        return defaultValue;
    }

    /// <summary>
    /// Write an integer local setting as text.
    /// </summary>
    /// <param name="settingName">Setting name.</param>
    /// <param name="value">Setting value.</param>
    public static void WriteLocalInt32(SettingNames settingName, int value)
        => WriteLocalSetting(settingName, value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// Delete local setting.
    /// </summary>
    /// <param name="settingName">Setting name.</param>
    public static void DeleteLocalSetting(SettingNames settingName)
        => GlobalDependencies.Kernel.GetRequiredService<ISettingsToolkit>().DeleteLocalSetting(settingName.ToString());

    /// <summary>
    /// Whether the setting to be read has been created locally.
    /// </summary>
    /// <param name="settingName">Setting name.</param>
    /// <returns><c>true</c> means the local setting exists, <c>false</c> means it does not exist.</returns>
    public static bool IsSettingKeyExist(SettingNames settingName)
        => GlobalDependencies.Kernel.GetRequiredService<ISettingsToolkit>().IsSettingKeyExist(settingName.ToString());

    protected override Microsoft.Windows.Storage.ApplicationDataContainer GetSettingContainer()
    {
        if (_settingContainer != null)
        {
            return _settingContainer;
        }

        _settingContainer = Microsoft.Windows.Storage.ApplicationData.GetDefault().LocalSettings.CreateContainer("v1", Microsoft.Windows.Storage.ApplicationDataCreateDisposition.Always);
        return _settingContainer;
    }
}
