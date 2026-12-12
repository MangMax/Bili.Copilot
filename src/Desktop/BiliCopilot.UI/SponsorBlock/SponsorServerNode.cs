// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手服务器节点.
/// </summary>
/// <param name="Id">节点标识.</param>
/// <param name="Address">节点基地址（已规范化，以 / 结尾）.</param>
/// <param name="Kind">节点类别（primary / alias / mirror）.</param>
public sealed record SponsorServerNode(string Id, Uri Address, string Kind)
{
    /// <summary>
    /// 是否为 HTTPS 节点。只有 HTTPS 节点才允许承载投票、提交等写入操作.
    /// </summary>
    public bool IsHttps => string.Equals(Address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 官方服务器节点清单快照，版本号单调递增.
/// </summary>
/// <param name="Version">清单版本.</param>
/// <param name="Nodes">节点列表.</param>
/// <param name="UpdatedUtc">最近一次应用该清单的时间.</param>
public sealed record SponsorServerSnapshot(int Version, IReadOnlyList<SponsorServerNode> Nodes, DateTimeOffset? UpdatedUtc = null);

/// <summary>
/// 空降助手服务器使用选项：自定义服务器地址与是否允许只读回退官方 HTTP 镜像.
/// </summary>
/// <param name="CustomServerAddress">自定义服务器地址（原始输入），为空表示自动使用官方节点.</param>
/// <param name="AllowHttpMirrorFallback">是否允许在官方 HTTPS 节点之后回退到官方明文 HTTP 镜像（仅只读查询）.</param>
public sealed record SponsorServerOptions(string? CustomServerAddress, bool AllowHttpMirrorFallback);

/// <summary>
/// 一次 OTA 清单刷新的结果.
/// </summary>
/// <param name="Updated">是否应用了新版本清单.</param>
/// <param name="ReachedSource">是否成功连接到了清单来源.</param>
/// <param name="Version">刷新后的当前清单版本.</param>
/// <param name="SourceKind">来源类别：official-ota / upstream-snapshot / none.</param>
/// <param name="Reason">结果原因：Updated / UpToDate / RateLimited / Unreachable.</param>
public readonly record struct SponsorOtaRefreshResult(
    bool Updated,
    bool ReachedSource,
    int Version,
    string SourceKind,
    string Reason);

/// <summary>
/// 持久化的自定义服务器值经迁移规则处理后的结果.
/// </summary>
/// <param name="EffectiveAddress">生效的自定义服务器地址（规范化形式），为空表示自动模式.</param>
/// <param name="RequiresRewrite">持久化值是否需要回写为规范化形式或清除.</param>
/// <param name="RewrittenValue">需要回写时的新值；为 <c>null</c> 表示应删除该设置项.</param>
public readonly record struct SponsorCustomServerMigration(
    string? EffectiveAddress,
    bool RequiresRewrite,
    string? RewrittenValue);
