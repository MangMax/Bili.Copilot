using BiliCopilot.UI.PlaybackRouting;

namespace BiliCopilot.UI.Tests;

public sealed class PlaybackRoutingTests
{
    [Fact]
    public void Auto_PrefersLowerRiskAndPreservesSignedUrl()
    {
        const string backup = "https://upos-sz-mirrorali.bilivideo.com/video?sign=A%2fb&x=1";
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered(
            "https://a.mountaintoys.cn/video", [backup]).FirstOrDefault()?.Url);
    }
    [Fact]
    public void ExplicitRoutes_RespectNoP2PBeforePreferenceAndKeepAllRiskFallback()
    {
        const string primary = "https://a.mountaintoys.cn/video";
        const string backup = "https://upos-sz-mirrorcos.bilivideo.com/video";
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Primary).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Primary, true).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered("https://safe.example/video", [backup], PlaybackRoutePreference.Backup).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, null, PlaybackRoutePreference.Backup, true).FirstOrDefault()?.Url);
    }
    [Theory]
    [InlineData((int)PlaybackRoutePreference.Ali, "upos-sz-mirrorali.bilivideo.com")]
    [InlineData((int)PlaybackRoutePreference.Tencent, "upos-sz-mirrorcos.bilivideo.com")]
    [InlineData((int)PlaybackRoutePreference.Huawei, "upos-sz-mirror08ct.bilivideo.com")]
    [InlineData((int)PlaybackRoutePreference.Overseas, "upos-hz-mirrorakam.akamaized.net")]
    public void Provider_SelectsOnlyMatchingSignedCandidate(int preferenceValue, string host)
    {
        var preference = (PlaybackRoutePreference)preferenceValue;
        var matching = "https://" + host + "/v?sign=Exact%2F";
        Assert.Equal(matching, PlaybackRouteSelector.SelectOrdered("https://safe.example/v", [matching], preference).FirstOrDefault()?.Url);
        Assert.Equal("https://safe.example/v", PlaybackRouteSelector.SelectOrdered("https://safe.example/v", ["https://" + host + ".evil.example/v"], preference).FirstOrDefault()?.Url);
    }

    [Theory]
    [InlineData("szbdyd.com")]
    [InlineData("mountaintoys.cn")]
    [InlineData("qrstuvwxyzab.com")]
    [InlineData("zhenidc.cn")]
    [InlineData("mcdn.bilivideo.cn")]
    [InlineData("mcdn.bilivideo.com")]
    [InlineData("pcdn.bilivideo.com")]
    [InlineData("gotcha.bilivideo.com")]
    public void Auto_RiskUsesDomainBoundaries(string domain)
    {
        const string safe = "https://safe.example/v";
        Assert.Equal(safe, PlaybackRouteSelector.SelectOrdered("https://" + domain + "/v", [safe]).FirstOrDefault()?.Url);
        Assert.Equal(safe, PlaybackRouteSelector.SelectOrdered("https://A." + domain.ToUpperInvariant() + ".:443/v", [safe]).FirstOrDefault()?.Url);
        var unrelated = "https://not" + domain + "/v";
        Assert.Equal(unrelated, PlaybackRouteSelector.SelectOrdered(unrelated, [safe]).FirstOrDefault()?.Url);
        unrelated = "https://" + domain + ".example/v";
        Assert.Equal(unrelated, PlaybackRouteSelector.SelectOrdered(unrelated, [safe]).FirstOrDefault()?.Url);
        Assert.Equal(safe, PlaybackRouteSelector.SelectOrdered(safe + "?host=" + domain, ["https://a.mountaintoys.cn/v"]).FirstOrDefault()?.Url?.Split('?')[0]);
    }

    [Fact]
    public void EmptyInvalidDuplicateAndMissingPreferredCandidates_FallBackStably()
    {
        const string primary = "https://safe.example/v?sign=one";
        const string backup = "https://other.example/v?sign=two";
        Assert.Null(PlaybackRouteSelector.SelectOrdered(null, null).FirstOrDefault()?.Url);
        Assert.Null(PlaybackRouteSelector.SelectOrdered("invalid", ["", "file:///local", "ftp://example/v"]).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered(primary, [primary, backup, backup], PlaybackRoutePreference.Backup).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [primary], PlaybackRoutePreference.Backup).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Ali).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup]).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered("https://127.0.0.1/v", [backup]).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered("https://[::1]/v", [backup]).FirstOrDefault()?.Url);
    }
    [Fact]
    public void Settings_DefaultAndEveryChoiceRoundTripWithoutPersistingUrls()
    {
        BiliCopilot.UI.Toolkits.NavigationTestServices.Settings.Value = new();
        Assert.Equal(0, new BiliCopilot.UI.ViewModels.View.SettingsPageViewModel().PlaybackRouteIndex);
        foreach (var choice in new[] { 1, 2, 3, 4, 5, 6, 0 })
        {
            var settings = new BiliCopilot.UI.ViewModels.View.SettingsPageViewModel();
            settings.PlaybackRouteIndex = choice;
            Assert.Equal(choice, new BiliCopilot.UI.ViewModels.View.SettingsPageViewModel().PlaybackRouteIndex);
            Assert.Equal((PlaybackRoutePreference)choice, PlaybackRouteSettings.ReadPreference());
            Assert.IsType<int>(Assert.Single(BiliCopilot.UI.Toolkits.NavigationTestServices.Settings.Value).Value);
        }
        BiliCopilot.UI.Toolkits.SettingsToolkit.WriteLocalSetting(BiliCopilot.UI.Models.Constants.SettingNames.PlaybackRoutePreference, 999);
        Assert.Equal(PlaybackRoutePreference.Auto, PlaybackRouteSettings.ReadPreference());
    }

    [Fact]
    public void CoolingHost_IsDemotedBehindHealthyCandidates()
    {
        // 失败冷却中的主机排到健康候选之后，即使它是偏好匹配者。
        var health = new CdnHostHealth();
        var now = DateTimeOffset.UtcNow;
        const string cooling = "https://upos-sz-mirrorali.bilivideo.com/v?sign=one";
        const string healthy = "https://upos-sz-mirrorcos.bilivideo.com/v?sign=two";
        health.ReportFailure("upos-sz-mirrorali.bilivideo.com", now);
        var ordered = PlaybackRouteSelector.SelectOrdered(
            cooling, [healthy], PlaybackRoutePreference.Ali, health: health, now: now);
        Assert.Equal(healthy, ordered[0].Url);
        Assert.Equal(cooling, ordered[1].Url);
    }

    [Fact]
    public void CoolingExpiry_RestoresNormalOrdering()
    {
        // 冷却期过后失败记录失效，主机恢复正常的偏好/风险排序。
        var health = new CdnHostHealth();
        var reported = DateTimeOffset.UtcNow;
        var after = reported + PlaybackNetworkPolicy.HostFailureCooldown + TimeSpan.FromSeconds(1);
        const string preferred = "https://upos-sz-mirrorali.bilivideo.com/v?sign=one";
        const string other = "https://upos-sz-mirrorcos.bilivideo.com/v?sign=two";
        health.ReportFailure("upos-sz-mirrorali.bilivideo.com", reported);
        Assert.False(health.IsCoolingDown("upos-sz-mirrorali.bilivideo.com", after));
        var ordered = PlaybackRouteSelector.SelectOrdered(
            preferred, [other], PlaybackRoutePreference.Ali, health: health, now: after);
        Assert.Equal(preferred, ordered[0].Url);
    }

    [Fact]
    public void UnknownAndEmptyHosts_NeverCoolDown()
    {
        var health = new CdnHostHealth();
        var now = DateTimeOffset.UtcNow;
        health.ReportFailure(string.Empty, now);
        Assert.False(health.IsCoolingDown(string.Empty, now));
        Assert.False(health.IsCoolingDown("never-reported.example.com", now));
    }

    [Fact]
    public void Deadline_ParsedFromSignedUrl()
    {
        var parsed = CdnHost.GetDeadline("https://upos-sz-mirrorcos.bilivideo.com/v?deadline=1893456000&sign=abc");
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1893456000), parsed);
        Assert.Null(CdnHost.GetDeadline("https://upos-sz-mirrorcos.bilivideo.com/v?sign=abc"));
        Assert.Null(CdnHost.GetDeadline("not-a-url"));
        Assert.Null(CdnHost.GetDeadline(null));
    }

    [Fact]
    public void SelectOrdered_IncludesEveryDistinctValidCandidate()
    {
        // 中转候选表必须完整：每个合法地址都是自动换节点的潜在目标，顺序与 Select 的第一候选一致。
        const string primary = "https://upos-sz-mirrorali.bilivideo.com/v?sign=one";
        const string backup1 = "https://upos-sz-mirrorcos.bilivideo.com/v?sign=two";
        const string backup2 = "https://cn-hbcd-cu-01-02.bilivideo.com/v?sign=three";
        var ordered = PlaybackRouteSelector.SelectOrdered(primary, [backup1, backup2, backup1]);
        Assert.Equal(3, ordered.Count);
        Assert.Equal(primary, ordered[0].Url);
    }
    [Fact]
    public void AllRiskFallbackAndProviderTies_PreserveApiOrder()
    {
        const string primary = "https://a.mountaintoys.cn/v";
        const string backup = "https://b.szbdyd.com/v";
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Auto, true).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Huawei, true).FirstOrDefault()?.Url);
        Assert.Equal(backup, PlaybackRouteSelector.SelectOrdered(primary, [backup], PlaybackRoutePreference.Backup, true).FirstOrDefault()?.Url);
        const string firstAli = "https://UPOS-SZ-MIRRORALI.BILIVIDEO.COM.:443/v?signature=A%2f";
        const string secondAli = "https://upos-sz-mirroralib.bilivideo.com/v";
        Assert.Equal(firstAli, PlaybackRouteSelector.SelectOrdered("https://safe.example/v", [firstAli, secondAli], PlaybackRoutePreference.Ali).FirstOrDefault()?.Url);
        Assert.Equal(primary, PlaybackRouteSelector.SelectOrdered(primary, [backup], (PlaybackRoutePreference)999).FirstOrDefault()?.Url);
    }
}
