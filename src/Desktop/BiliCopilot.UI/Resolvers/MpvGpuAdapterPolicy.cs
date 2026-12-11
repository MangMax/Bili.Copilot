// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;

namespace BiliCopilot.UI.Resolvers;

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
/// 显卡适配器传递计划：按解码偏好决定要传给 mpv 的 D3D11 适配器或 Vulkan 设备名.
/// </summary>
internal readonly record struct MpvGpuAdapterPlan(
    string? EffectiveD3D11Adapter,
    string? EffectiveVulkanDevice);

/// <summary>
/// 显卡适配器选择策略：用户偏好优先，偏好不可用（设备已移除）时安全回退 mpv 自动选择.
/// </summary>
internal static class MpvGpuAdapterPolicy
{
    /// <summary>
    /// 按解码偏好选择用户配置的适配器名来源；自定义配置或不受 mpv 接管的解码路径返回 <see langword="null"/>.
    /// </summary>
    internal static string? SelectPreferredAdapterName(
        PreferDecodeType decodeType,
        bool hasCustomConfig,
        string? d3d11AdapterName,
        string? vulkanDeviceName)
    {
        if (hasCustomConfig || decodeType == PreferDecodeType.Custom)
        {
            return null;
        }

        return decodeType == PreferDecodeType.Vulkan
            ? MpvRenderProfilePolicy.NormalizeAdapterPreference(vulkanDeviceName)
            : MpvRenderProfilePolicy.NormalizeAdapterPreference(d3d11AdapterName);
    }

    /// <summary>
    /// 生成传递计划：只有用户偏好命中 DXGI 枚举结果时才真实传递，否则保持 mpv 默认自动选择.
    /// </summary>
    internal static MpvGpuAdapterPlan Resolve(
        PreferDecodeType decodeType,
        bool hasCustomConfig,
        string? d3d11AdapterName,
        string? vulkanDeviceName,
        RenderAdapterSelection selection)
    {
        var preferred = SelectPreferredAdapterName(decodeType, hasCustomConfig, d3d11AdapterName, vulkanDeviceName);
        var effectiveName = selection.AdapterMatched ? selection.MatchedAdapterName : null;
        var isVulkan = !hasCustomConfig && decodeType == PreferDecodeType.Vulkan;
        var applies = preferred is not null && effectiveName is not null;

        return new MpvGpuAdapterPlan(
            EffectiveD3D11Adapter: applies && !isVulkan ? effectiveName : null,
            EffectiveVulkanDevice: applies && isVulkan ? effectiveName : null);
    }

    /// <summary>
    /// 从 DXGI 适配器列表选择适配器：用户偏好优先（不区分大小写精确匹配描述名），
    /// 否则选第一块非软件适配器；全部不可用或列表为空时报告查询失败.
    /// </summary>
    internal static RenderAdapterSelection SelectAdapter(IReadOnlyList<DxgiAdapterEntry> adapters, string? preferredAdapterName)
    {
        var normalized = MpvRenderProfilePolicy.NormalizeAdapterPreference(preferredAdapterName);
        var wasPreferredRequested = normalized is not null;
        if (adapters.Count == 0)
        {
            return new(default, null, AdapterMatched: false, WasPreferredRequested: wasPreferredRequested);
        }

        if (normalized is not null)
        {
            for (var i = 0; i < adapters.Count; i++)
            {
                var candidate = adapters[i];
                var candidateName = candidate.Description.Trim();
                if (candidateName.Length > 0 && string.Equals(candidateName, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return new(candidate.ToRenderAdapterInfo(), candidateName, AdapterMatched: true, WasPreferredRequested: true);
                }
            }

            // 保存的显卡已经不在系统中（换卡/禁用），不把它传给 mpv，回退自动选择.
            var fallback = SelectDefaultAdapter(adapters);
            return new(fallback.ToRenderAdapterInfo(), MatchedAdapterName: null, AdapterMatched: false, WasPreferredRequested: true);
        }

        var selected = SelectDefaultAdapter(adapters);
        return new(selected.ToRenderAdapterInfo(), MatchedAdapterName: null, AdapterMatched: true, WasPreferredRequested: false);
    }

    private static DxgiAdapterEntry SelectDefaultAdapter(IReadOnlyList<DxgiAdapterEntry> adapters)
    {
        for (var i = 0; i < adapters.Count; i++)
        {
            var entry = adapters[i];
            if (!entry.IsSoftware && entry.VendorId != MpvRenderProfilePolicy.MicrosoftBasicVendorId)
            {
                return entry;
            }
        }

        return adapters[0];
    }
}
