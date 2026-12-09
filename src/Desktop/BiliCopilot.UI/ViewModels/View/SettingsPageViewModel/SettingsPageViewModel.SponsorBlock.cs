// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.SponsorBlock;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 设置页面视图模型的空降助手部分.
/// </summary>
public sealed partial class SettingsPageViewModel
{
    /// <summary>
    /// 空降助手按类别配置的行为.
    /// </summary>
    public ObservableCollection<SponsorBlockCategorySettingViewModel> SponsorBlockCategorySettings { get; } = [];

    /// <summary>
    /// 是否可以手动更新节点清单.
    /// </summary>
    public bool CanRefreshSponsorBlockServerList => !IsSponsorBlockServerListRefreshing;

    private void InitializeSponsorBlockSettings()
    {
        if (SponsorBlockCategorySettings.Count > 0)
        {
            return;
        }

        AllowSponsorBlockHttpMirror = SponsorServerSettings.ReadAllowHttpMirror();
        SponsorBlockCustomServerInput = SponsorServerSettings.ReadCustomServer()?.TrimEnd('/') ?? string.Empty;
        UpdateSponsorBlockServerStatus();

        foreach (var category in SponsorBlockBehaviorSettings.Categories)
        {
            SponsorBlockCategorySettings.Add(new SponsorBlockCategorySettingViewModel(
                category,
                SponsorBlockBehaviorSettings.Read(category),
                SponsorBlockCategoryHelper.GetDisplayName(category),
                SponsorBlockBehaviorSettings.Write,
                SponsorBlockColorSettings.Read(category),
                SponsorBlockColorSettings.Write,
                SponsorBlockColorSettings.Reset,

                // 默认色取决于元素所在主题，纯逻辑层无法判断，
                // 这里只给一个兜底值；控件加载后会用实际主题重新推入.
                null,
                ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockColorDefault)));
        }
    }

    /// <summary>
    /// 应用自定义服务器地址：校验并规范化输入，留空或填写官方主节点（含旧 www 形式）时恢复自动模式.
    /// </summary>
    [RelayCommand]
    private void ApplySponsorBlockCustomServer()
    {
        var input = SponsorBlockCustomServerInput;
        if (!SponsorServerRegistry.TryNormalizeServerAddress(input, out var normalized, out var isHttps))
        {
            SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockCustomServerInvalid));
            return;
        }

        if (normalized is null)
        {
            ResetSponsorBlockCustomServer();
            return;
        }

        // 与读取侧的迁移规则保持一致：官方主节点（含旧 www 前缀）归并到自动模式，附带故障切换能力.
        var canonical = normalized.AbsoluteUri;
        if (string.Equals(canonical, SponsorServerRegistry.DefaultPrimaryUrl, StringComparison.Ordinal)
            || string.Equals(canonical, SponsorServerRegistry.LegacyPrimaryUrl, StringComparison.Ordinal))
        {
            ResetSponsorBlockCustomServer();
            return;
        }

        SponsorServerSettings.WriteCustomServer(canonical);
        SponsorBlockCustomServerInput = canonical.TrimEnd('/');
        UpdateSponsorBlockServerStatus();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(
            isHttps ? StringNames.SponsorBlockCustomServerAppliedHttps : StringNames.SponsorBlockCustomServerAppliedHttp));
    }

    /// <summary>
    /// 恢复自动使用官方节点.
    /// </summary>
    [RelayCommand]
    private void ResetSponsorBlockCustomServer()
    {
        SponsorServerSettings.WriteCustomServer(null);
        SponsorBlockCustomServerInput = string.Empty;
        UpdateSponsorBlockServerStatus();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockCustomServerRestored));
    }

    /// <summary>
    /// 手动更新官方节点清单：先尝试官方 HTTPS 节点的 OTA 接口，全部失败时退回上游仓库快照.
    /// </summary>
    [RelayCommand]
    private async Task RefreshSponsorBlockServerListAsync()
    {
        if (IsSponsorBlockServerListRefreshing)
        {
            return;
        }

        IsSponsorBlockServerListRefreshing = true;
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerRefreshing));
        try
        {
            var registry = this.Get<SponsorServerRegistry>();
            using var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                UseCookies = false,
                UseDefaultCredentials = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            var result = await registry.RefreshFromOtaAsync(http, allowFallbackSnapshot: true, isManual: true, CancellationToken.None);

            var sourceName = ResourceToolkit.GetLocalizedString(
                result.SourceKind == "upstream-snapshot" ? StringNames.SponsorBlockServerSourceSnapshot : StringNames.SponsorBlockServerSourceOfficial);
            var feedback = result.Reason switch
            {
                "Updated" => string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListUpdatedTemplate), result.Version, sourceName),
                "UpToDate" => string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListUpToDateTemplate), result.Version, sourceName),
                "RateLimited" => ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListRateLimited),
                _ => ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListUnreachable),
            };
            SetSponsorBlockServerFeedback(feedback);
        }
        catch (Exception ex)
        {
            this.Get<ILogger<SettingsPageViewModel>>().LogDebug(ex, "手动更新空降助手节点清单失败");
            SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListUnreachable));
        }
        finally
        {
            IsSponsorBlockServerListRefreshing = false;
            UpdateSponsorBlockServerStatus();
        }
    }

    /// <summary>
    /// 根据当前配置与注册表状态重组节点状态文案.
    /// </summary>
    private void UpdateSponsorBlockServerStatus()
    {
        var customServer = SponsorServerSettings.ReadCustomServer();
        var allowMirror = SponsorServerSettings.ReadAllowHttpMirror();
        string status;
        if (!string.IsNullOrWhiteSpace(customServer)
            && SponsorServerRegistry.TryNormalizeServerAddress(customServer, out var custom, out var isHttps)
            && custom is not null)
        {
            var template = ResourceToolkit.GetLocalizedString(
                isHttps ? StringNames.SponsorBlockServerStatusCustomHttps : StringNames.SponsorBlockServerStatusCustomHttp);
            status = string.Format(template, custom.AbsoluteUri.TrimEnd('/'));
        }
        else
        {
            var registry = this.Get<SponsorServerRegistry>();
            var snapshot = registry.CurrentSnapshot;
            var cooled = registry.GetCooledNodeAddresses();
            var mirrorSuffix = ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerStatusMirrorSuffix);
            var cooledSuffix = ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerStatusCooledSuffix);

            string FormatNode(SponsorServerNode node)
            {
                var host = node.Address.Authority;
                var suffix = cooled.Contains(node.Address.AbsoluteUri) ? cooledSuffix
                    : !node.IsHttps ? mirrorSuffix
                    : string.Empty;
                return host + suffix;
            }

            var httpsNodes = snapshot.Nodes.Where(node => node.IsHttps).Select(FormatNode).ToArray();
            var chain = httpsNodes.Length > 0 ? string.Join(" → ", httpsNodes) : SponsorServerRegistry.DefaultPrimaryUrl.TrimEnd('/');
            if (allowMirror)
            {
                var httpNodes = snapshot.Nodes.Where(node => !node.IsHttps).Select(FormatNode).ToArray();
                if (httpNodes.Length > 0)
                {
                    chain += " → " + string.Join(" / ", httpNodes);
                }
            }

            status = string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerStatusAuto), snapshot.Version, chain);
        }

        SponsorBlockServerStatusText = status;
    }

    private void SetSponsorBlockServerFeedback(string? feedback)
    {
        SponsorBlockServerFeedbackText = feedback;
        IsSponsorBlockServerFeedbackVisible = !string.IsNullOrEmpty(feedback);
    }

    partial void OnAllowSponsorBlockHttpMirrorChanged(bool value)
    {
        SponsorServerSettings.WriteAllowHttpMirror(value);
        UpdateSponsorBlockServerStatus();
    }
}
