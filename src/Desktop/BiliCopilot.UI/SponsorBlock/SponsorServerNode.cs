// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json.Serialization;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手服务器节点.
/// </summary>
/// <param name="Address">节点基地址（已规范化，以 / 结尾）.</param>
public sealed record SponsorServerNode(Uri Address)
{
    // 刷新只成功一半时，保留另一个来源上次提供的节点。
    [JsonInclude]
    internal bool InCatalog { get; init; }

    [JsonInclude]
    internal bool InLiveList { get; init; }

    internal bool IsPrimary => Address.AbsoluteUri is SponsorServerRegistry.DefaultPrimaryUrl or SponsorServerRegistry.OfficialAliasUrl;

    [JsonIgnore]
    public bool IsHttps => string.Equals(Address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 官方服务器节点清单快照，版本号单调递增.
/// </summary>
/// <param name="Version">清单版本.</param>
/// <param name="Nodes">节点列表.</param>
/// <param name="UpdatedUtc">最近一次应用该清单的时间.</param>
public sealed record SponsorServerSnapshot(int Version, IReadOnlyList<SponsorServerNode> Nodes, DateTimeOffset? UpdatedUtc = null)
{
    [JsonInclude]
    internal DateOnly? CatalogDate { get; init; }
}

/// <summary>
/// 空降助手服务器使用选项：自定义服务器地址与是否允许只读回退官方 HTTP 镜像.
/// </summary>
/// <param name="CustomServerAddress">自定义服务器地址（原始输入），为空表示自动使用官方节点.</param>
/// <param name="AllowHttpMirrorFallback">是否允许在官方 HTTPS 节点之后回退到官方明文 HTTP 镜像（仅只读查询）.</param>
public sealed record SponsorServerOptions(string? CustomServerAddress, bool AllowHttpMirrorFallback);

/// <summary>
/// 社区清单刷新结果。
/// </summary>
internal enum SponsorCatalogRefreshResult
{
    Cached,
    Updated,
    Partial,
    Failed,
}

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
