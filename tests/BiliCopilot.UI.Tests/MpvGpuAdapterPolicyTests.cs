// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

public sealed class MpvGpuAdapterPolicyTests
{
    private static readonly DxgiAdapterEntry Nvidia = new("NVIDIA GeForce RTX 4070", 0x10DE, 12UL * 1024 * 1024 * 1024, false);
    private static readonly DxgiAdapterEntry Intel = new("Intel(R) UHD Graphics 770", 0x8086, 128UL * 1024 * 1024, false);
    private static readonly DxgiAdapterEntry BasicRender = new("Microsoft Basic Render Driver", 0x1414, 0, true);

    private static DxgiAdapterEntry[] MixedAdapters => [Nvidia, Intel];

    [Fact]
    public void DefaultSelectionPrefersNonSoftwareAdapterInEnumerationOrder()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter([BasicRender, Intel], preferredAdapterName: null);
        Assert.True(selection.AdapterMatched);
        Assert.Equal(0x8086u, selection.Adapter.VendorId);
    }

    [Fact]
    public void PreferredAdapterMatchesCaseInsensitiveDescription()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, "intel(r) uhd graphics 770");
        Assert.True(selection.AdapterMatched);
        Assert.True(selection.WasPreferredRequested);
        Assert.Equal(Intel.Description, selection.MatchedAdapterName);
    }

    [Fact]
    public void RemovedAdapterFallsBackToDefaultWithoutBeingPassedToMpv()
    {
        // 保存的显卡已被拔出/禁用：报告未命中，计划里不传任何适配器给 mpv.
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, "AMD Radeon RX 7900 XTX");
        Assert.False(selection.AdapterMatched);
        Assert.True(selection.WasPreferredRequested);
        Assert.Null(selection.MatchedAdapterName);

        var plan = MpvGpuAdapterPolicy.Resolve(PreferDecodeType.D3D11, false, "AMD Radeon RX 7900 XTX", "Auto", selection);
        Assert.Null(plan.EffectiveD3D11Adapter);
        Assert.Null(plan.EffectiveVulkanDevice);
    }

    [Fact]
    public void EmptyAdapterListReportsQueryFailure()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter([], preferredAdapterName: null);
        Assert.False(selection.AdapterMatched);
        Assert.False(selection.Adapter.QuerySucceeded);
    }

    [Fact]
    public void D3D11DecodeUsesD3D11AdapterSetting()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, Intel.Description);
        var plan = MpvGpuAdapterPolicy.Resolve(PreferDecodeType.D3D11, false, Intel.Description, Nvidia.Description, selection);
        Assert.Equal(Intel.Description, plan.EffectiveD3D11Adapter);
        Assert.Null(plan.EffectiveVulkanDevice);
    }

    [Fact]
    public void VulkanDecodeUsesVulkanDeviceSetting()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, Nvidia.Description);
        var plan = MpvGpuAdapterPolicy.Resolve(PreferDecodeType.Vulkan, false, Intel.Description, Nvidia.Description, selection);
        Assert.Null(plan.EffectiveD3D11Adapter);
        Assert.Equal(Nvidia.Description, plan.EffectiveVulkanDevice);
    }

    [Fact]
    public void AutoAdapterPreferencePassesNothingToMpv()
    {
        // Auto/空偏好 = 保持 mpv 默认自动选择.
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, "Auto");
        var plan = MpvGpuAdapterPolicy.Resolve(PreferDecodeType.D3D11, false, "Auto", "Auto", selection);
        Assert.Null(plan.EffectiveD3D11Adapter);
    }

    [Fact]
    public void CustomConfigNeverPassesAdapter()
    {
        var selection = MpvGpuAdapterPolicy.SelectAdapter(MixedAdapters, Intel.Description);
        var plan = MpvGpuAdapterPolicy.Resolve(PreferDecodeType.Custom, hasCustomConfig: true, Intel.Description, "Auto", selection);
        Assert.Null(plan.EffectiveD3D11Adapter);
        Assert.Null(plan.EffectiveVulkanDevice);
    }

    [Fact]
    public void AutoDecodeTypeUsesD3D11AdapterSetting()
    {
        // 自动解码走 D3D11 渲染链，应读 D3D11 适配器设置.
        var preferred = MpvGpuAdapterPolicy.SelectPreferredAdapterName(PreferDecodeType.Auto, false, Intel.Description, Nvidia.Description);
        Assert.Equal(Intel.Description, preferred);
    }

    [Fact]
    public void CustomDecodeTypeIgnoresAdapterSettings()
        => Assert.Null(MpvGpuAdapterPolicy.SelectPreferredAdapterName(PreferDecodeType.Custom, false, Intel.Description, "Auto"));
}
