// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.SponsorBlock;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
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

    private void InitializeSponsorBlockSettings()
    {
        if (SponsorBlockCategorySettings.Count > 0)
        {
            return;
        }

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
    /// 应用自定义服务器地址，留空时恢复社区节点.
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

        var canonical = normalized.AbsoluteUri;
        if (SponsorServerRegistry.IsRetiredServer(normalized))
        {
            SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerRetiredAddress));
            return;
        }

        SponsorServerSettings.WriteCustomServer(canonical);
        SponsorBlockCustomServerInput = canonical.TrimEnd('/');
        UpdateSponsorBlockServerStatus();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(
            isHttps ? StringNames.SponsorBlockCustomServerAppliedHttps : StringNames.SponsorBlockCustomServerAppliedHttp));
    }

    /// <summary>
    /// 清除自定义服务器地址.
    /// </summary>
    [RelayCommand]
    private void ResetSponsorBlockCustomServer()
    {
        SponsorServerSettings.WriteCustomServer(null);
        SponsorBlockCustomServerInput = string.Empty;
        UpdateSponsorBlockServerStatus();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockCustomServerRestored));
    }

    [RelayCommand]
    private async Task CheckSponsorBlockServersAsync()
    {
        var service = this.Get<SponsorBlockService>();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockRefreshing));
        var refresh = await service.RefreshCommunityServersAsync();
        if (!IsSponsorBlockCommunityMode)
        {
            return;
        }

        UpdateSponsorBlockServerStatus();
        SetSponsorBlockServerFeedback(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockChecking));
        var results = await service.CheckCommunityServersAsync();
        if (!IsSponsorBlockCommunityMode)
        {
            return;
        }

        var lines = new List<string>();
        if (refresh is SponsorCatalogRefreshResult.Failed or SponsorCatalogRefreshResult.Partial)
        {
            lines.Add(ResourceToolkit.GetLocalizedString(refresh == SponsorCatalogRefreshResult.Failed
                ? StringNames.SponsorBlockRefreshFailed : StringNames.SponsorBlockRefreshPartial));
        }

        foreach (var group in results.GroupBy(result => result.Available).OrderByDescending(group => group.Key))
        {
            var format = ResourceToolkit.GetLocalizedString(group.Key
                ? StringNames.SponsorBlockServerAvailable : StringNames.SponsorBlockServerUnavailable);
            lines.Add(string.Format(format, group.Count(), string.Join("、", group.Select(result => result.Host))));
        }

        SetSponsorBlockServerFeedback(string.Join(Environment.NewLine, lines));
    }

    private void UpdateSponsorBlockServerStatus()
    {
        var address = SponsorServerSettings.ReadCustomServer();
        IsSponsorBlockCommunityMode = address is null;
        if (address is not null)
        {
            SponsorBlockServerStatusText = string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerStatusCustom), address.TrimEnd('/'));
            return;
        }

        var snapshot = this.Get<SponsorBlockService>().CommunityServers;
        var status = snapshot.UpdatedUtc is { } updated
            ? string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockServerListUpdated),
                snapshot.Nodes.Count, updated.ToLocalTime())
            : string.Format(ResourceToolkit.GetLocalizedString(StringNames.SponsorBlockCommunityServers),
                string.Join(" → ", snapshot.Nodes.Select(node => node.Address.Host)));
        if (status != SponsorBlockServerStatusText)
        {
            SetSponsorBlockServerFeedback(null);
            SponsorBlockServerStatusText = status;
        }
    }

    private void SetSponsorBlockServerFeedback(string? feedback)
    {
        SponsorBlockServerFeedbackText = feedback;
        IsSponsorBlockServerFeedbackVisible = !string.IsNullOrEmpty(feedback);
    }
}
