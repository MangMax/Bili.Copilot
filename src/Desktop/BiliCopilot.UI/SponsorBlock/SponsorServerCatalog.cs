// Copyright (c) Bili Copilot. All rights reserved.

using System.Globalization;
using System.Text.Json;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>合并社区 v4 清单与主站的实时镜像清单。</summary>
internal static class SponsorServerCatalog
{
    private static readonly Uri Upstream = new("https://raw.githubusercontent.com/BilibiliSponsorBlock/server_list/main/data/servers.json");
    private static readonly Uri CommunityCopy = new("https://nkbe.top/bilisponsorblock/servers.v4.json");
    private static readonly Uri Live = new(SponsorServerRegistry.DefaultPrimaryUrl + "api/mirror/list");
    private static readonly Uri LiveBackup = new(SponsorServerRegistry.OfficialAliasUrl + "api/mirror/list");

    internal static async Task<(SponsorServerSnapshot? Snapshot, SponsorCatalogRefreshResult Result)> FetchAsync(
        HttpClient client, SponsorServerSnapshot previous)
    {
        var catalogTask = FetchFeedAsync(client, Upstream, CommunityCopy, live: false, previous.CatalogDate);
        var liveTask = FetchFeedAsync(client, Live, LiveBackup, live: true, null);
        var catalog = await catalogTask.ConfigureAwait(false);
        var live = await liveTask.ConfigureAwait(false);
        if (catalog is null && live is null)
        {
            return (null, SponsorCatalogRefreshResult.Failed);
        }

        var listed = catalog?.Addresses ?? previous.Nodes.Where(n => n.InCatalog).Select(n => n.Address).ToArray();
        var active = live?.Addresses ?? previous.Nodes.Where(n => n.InLiveList).Select(n => n.Address).ToArray();
        var nodes = active.Union(listed).Select(address => new SponsorServerNode(address)
        {
            InCatalog = listed.Contains(address),
            InLiveList = active.Contains(address),
        }).ToArray();

        var snapshot = new SponsorServerSnapshot(previous.Version + 1, nodes)
        {
            CatalogDate = catalog?.Date ?? previous.CatalogDate,
        };
        return (snapshot, catalog is null || live is null ? SponsorCatalogRefreshResult.Partial : SponsorCatalogRefreshResult.Updated);
    }

    private static async Task<Feed?> FetchFeedAsync(HttpClient client, Uri first, Uri backup, bool live, DateOnly? minimumDate)
    {
        foreach (var url in new[] { first, backup })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                await response.Content.LoadIntoBufferAsync(128 * 1024, timeout.Token).ConfigureAwait(false);
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                if (Parse(bytes, live) is { } feed && (minimumDate is null || feed.Date >= minimumDate))
                {
                    return feed;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or FormatException)
            {
                // 错误响应、超时或内容损坏均尝试同一清单的备用源。
            }
        }

        return null;
    }

    private static Feed? Parse(byte[] bytes, bool live)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(live ? "mirrors" : "servers", out var entries)
            || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() is 0 or > 256)
        {
            return null;
        }

        DateOnly? date = null;
        if (!live)
        {
            if (!root.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var version) || version != 4
                || !root.TryGetProperty("updatedAt", out var updated)
                || !DateOnly.TryParseExact(updated.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return null;
            }

            date = parsed;
        }

        var primary = new List<Uri>();
        var mirrors = new List<Uri>();
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty(live ? "type" : "role", out var role) || role.ValueKind != JsonValueKind.String
                || !entry.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String
                || !Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address)
                || !IsValidEndpoint(address))
            {
                continue;
            }

            if (role.GetString() == "primary")
            {
                primary.Add(new Uri(address, "/"));
            }
            else if (role.GetString() == "mirror")
            {
                mirrors.Add(new Uri(address, "/"));
            }
        }

        var addresses = primary.Concat(mirrors).Distinct().Take(32).ToArray();
        return addresses.Length == 0 ? null : new Feed(addresses, date);
    }

    internal static bool IsValidEndpoint(Uri address)
        => address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort
            && address.AbsolutePath is "/" or "/api" or "/api/"
            && address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0
            && address.HostNameType == UriHostNameType.Dns && !address.IsLoopback
            && address.IdnHost.Contains('.') && !address.IdnHost.EndsWith('.')
            && !address.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            && !address.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            && !SponsorServerRegistry.IsRetiredServer(address);

    private sealed record Feed(Uri[] Addresses, DateOnly? Date);
}
