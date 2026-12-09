// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;

namespace BiliCopilot.UI.Resolvers;

/// <summary>
/// 单个渲染适配器的关键信息：查询是否成功、厂商 ID 与专用显存字节数.
/// </summary>
internal readonly record struct RenderAdapterInfo(bool QuerySucceeded, uint VendorId, ulong DedicatedVideoMemory)
{
    /// <summary>
    /// 专用显存（MiB）.
    /// </summary>
    public ulong DedicatedMebibytes => DedicatedVideoMemory / (1024 * 1024);
}

/// <summary>
/// DXGI 枚举出的一个适配器条目.
/// </summary>
internal readonly record struct DxgiAdapterEntry(string Description, uint VendorId, ulong DedicatedVideoMemory, bool IsSoftware)
{
    internal RenderAdapterInfo ToRenderAdapterInfo()
        => new(true, VendorId, DedicatedVideoMemory);
}

/// <summary>
/// 适配器选择结果：最终用于档位判定的适配器、用户偏好是否命中、命中时的适配器名.
/// </summary>
internal readonly record struct RenderAdapterSelection(
    RenderAdapterInfo Adapter,
    string? MatchedAdapterName,
    bool AdapterMatched,
    bool WasPreferredRequested);

/// <summary>
/// 渲染档位判定结果与原因（用于诊断日志）.
/// </summary>
internal readonly record struct RenderProfileDecision(bool UseFast, string Reason);

/// <summary>
/// 低配硬件预设的判定策略：显存阈值、软件适配器与手动偏好的优先级.
/// </summary>
internal static class MpvRenderProfilePolicy
{
    /// <summary>
    /// 低配阈值：专用显存低于 1536 MiB 视为核显/入门显卡.
    /// </summary>
    internal const ulong WeakGpuMemoryThreshold = 1536UL * 1024 * 1024;

    /// <summary>
    /// Microsoft 基本显示适配器的厂商 ID（软件渲染）.
    /// </summary>
    internal const uint MicrosoftBasicVendorId = 0x1414;

    /// <summary>
    /// 规范化用户保存的适配器名：空白或 <c>Auto</c>（忽略大小写）视为未指定，返回 <see langword="null"/>.
    /// </summary>
    internal static string? NormalizeAdapterPreference(string? adapterName)
    {
        if (string.IsNullOrWhiteSpace(adapterName))
        {
            return null;
        }

        var trimmed = adapterName.Trim();
        return string.Equals(trimmed, "Auto", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    /// <summary>
    /// 按用户设置与硬件能力决定渲染档位：手动选择优先，自动档按硬件判定.
    /// </summary>
    /// <param name="setting">内置配置档位设置.</param>
    /// <param name="adapter">渲染适配器信息.</param>
    /// <param name="hasCustomConfig">是否使用自定义 mpv 配置文件（此时完全不插手）.</param>
    internal static RenderProfileDecision Decide(MpvBuiltInProfile setting, RenderAdapterInfo adapter, bool hasCustomConfig = false)
    {
        if (hasCustomConfig || setting != MpvBuiltInProfile.Auto)
        {
            return new(!hasCustomConfig && setting == MpvBuiltInProfile.Fast, "manual");
        }

        if (!adapter.QuerySucceeded)
        {
            return new(false, "query-failed");
        }

        if (adapter.VendorId == MicrosoftBasicVendorId)
        {
            return new(true, "software");
        }

        return adapter.DedicatedVideoMemory < WeakGpuMemoryThreshold
            ? new(true, "weak-gpu")
            : new(false, "capable-gpu");
    }

    /// <summary>
    /// 档位到下拉框索引的映射：自动 0、高质量 1、快速 2.
    /// </summary>
    internal static int ToComboBoxIndex(MpvBuiltInProfile setting)
        => setting switch
        {
            MpvBuiltInProfile.HighQuality => 1,
            MpvBuiltInProfile.Fast => 2,
            _ => 0,
        };

    /// <summary>
    /// 下拉框索引到档位的映射：自动 0、高质量 1、快速 2.
    /// </summary>
    internal static MpvBuiltInProfile FromComboBoxIndex(int index)
        => index switch
        {
            1 => MpvBuiltInProfile.HighQuality,
            2 => MpvBuiltInProfile.Fast,
            _ => MpvBuiltInProfile.Auto,
        };

    /// <summary>
    /// 旧版本默认写入“高质量”并不代表用户手动选择过，升级时一次性迁移为“自动”；
    /// 手动选过“快速”的用户保持不变.
    /// </summary>
    internal static MpvBuiltInProfile MigrateLegacyProfile(MpvBuiltInProfile profile)
        => profile == MpvBuiltInProfile.HighQuality ? MpvBuiltInProfile.Auto : profile;
}
