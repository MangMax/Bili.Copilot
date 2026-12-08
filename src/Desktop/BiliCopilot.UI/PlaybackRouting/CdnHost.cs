// Copyright (c) Bili Copilot. All rights reserved.

using System.Globalization;
using System.Text.RegularExpressions;

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// Reads what the player needs from a signed stream URL without keeping or logging the URL itself.
/// </summary>
internal static partial class CdnHost
{
    /// <summary>
    /// The category that stands for "no stream" in logs.
    /// </summary>
    public const string NoCategory = "n/a";

    /// <summary>
    /// The full host name, as the in-memory key of a node. It must never be logged.
    /// </summary>
    public static string GetKey(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : string.Empty;

    /// <summary>
    /// The kind of node behind a URL, with region, carrier and node numbers removed, so that it
    /// can be logged. The same kind is shared by every user of that CDN.
    /// </summary>
    public static string Classify(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return NoCategory;
        }

        var host = uri.Host.ToLowerInvariant();
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return "ip";
        }

        if (host.EndsWith(".szbdyd.com", StringComparison.Ordinal))
        {
            return "szbdyd";
        }

        if (host.Contains(".mcdn.bilivideo.", StringComparison.Ordinal))
        {
            return "mcdn";
        }

        // upos-sz-mirrorcos.bilivideo.com, upos-hz-mirrorakam.akamaized.net: the mirror name is the CDN vendor.
        var upos = UposRegex().Match(host);
        if (upos.Success)
        {
            var name = upos.Groups["name"].Value;
            return name.StartsWith("mirror", StringComparison.Ordinal) && name.Length > "mirror".Length
                ? "upos-mirror-" + name["mirror".Length..]
                : "upos-" + name;
        }

        // cn-gdfs-ct-01-06.bilivideo.com: a self-built node; region, carrier and numbers are dropped.
        if (NodeRegex().IsMatch(host))
        {
            return "cn-node";
        }

        if (host.EndsWith(".bilivideo.com", StringComparison.Ordinal) || host.EndsWith(".bilivideo.cn", StringComparison.Ordinal))
        {
            return "bilivideo-other";
        }

        return host.EndsWith(".akamaized.net", StringComparison.Ordinal) ? "akamai" : "other";
    }

    /// <summary>
    /// The time a signed URL stops working, from its deadline query parameter (Unix seconds).
    /// </summary>
    public static DateTimeOffset? GetDeadline(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            const string Name = "deadline=";
            if (pair.StartsWith(Name, StringComparison.Ordinal)
                && long.TryParse(pair.AsSpan(Name.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                && seconds > 0 && seconds < 253402300800)
            {
                return DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
        }

        return null;
    }

    [GeneratedRegex(@"^upos-[a-z0-9]+-(?<name>[a-z0-9]{1,16})\.", RegexOptions.CultureInvariant)]
    private static partial Regex UposRegex();

    [GeneratedRegex(@"^cn-[a-z0-9]+-[a-z0-9]+-\d+-\d+\.", RegexOptions.CultureInvariant)]
    private static partial Regex NodeRegex();
}
