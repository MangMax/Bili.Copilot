// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// The two streams of a DASH media; each one is read from an address of its own.
/// </summary>
internal enum PlaybackStreamKind
{
    Video,
    Audio,
}

/// <summary>
/// One address a stream can be read from: the signed URL exactly as the API returned it.
/// </summary>
/// <param name="Url">The signed URL. It must never be logged.</param>
/// <param name="HostKey">The full host name, the in-memory key of the node. It must never be logged.</param>
/// <param name="Category">The kind of node, safe to log.</param>
/// <param name="IsP2P">Whether the node is a P2P one.</param>
/// <param name="IsPrimary">Whether the API returned it as the main URL rather than a backup.</param>
internal sealed record StreamCandidate(string Url, string HostKey, string Category, bool IsP2P, bool IsPrimary = false);

internal static class StreamCandidates
{
    /// <summary>
    /// Lists the addresses of one stream in the order they should be tried: the order the API
    /// returned them, with P2P nodes moved back and hosts that failed recently moved behind those.
    /// </summary>
    /// <param name="baseUrl">The main URL.</param>
    /// <param name="backupUrls">The backup URLs.</param>
    /// <param name="excludeP2P">Drops P2P nodes while any other node is left.</param>
    /// <param name="isP2P">Recognizes the URL of a P2P node.</param>
    /// <param name="health">The record of failed hosts.</param>
    /// <param name="now">The current time.</param>
    public static IReadOnlyList<StreamCandidate> Build(
        string? baseUrl,
        IEnumerable<string?>? backupUrls,
        bool excludeP2P,
        Func<string, bool> isP2P,
        CdnHostHealth health,
        DateTimeOffset now)
    {
        var candidates = new List<StreamCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Add(baseUrl);
        foreach (var url in backupUrls ?? [])
        {
            Add(url);
        }

        if (excludeP2P && candidates.Exists(candidate => !candidate.IsP2P))
        {
            // With only P2P nodes on offer the list is kept, so the media still plays.
            candidates.RemoveAll(candidate => candidate.IsP2P);
        }

        // OrderBy is stable: candidates of the same rank keep the order of the API.
        return candidates
            .OrderBy(candidate => (health.IsCoolingDown(candidate.HostKey, now) ? 2 : 0) + (candidate.IsP2P ? 1 : 0))
            .ToList();

        void Add(string? url)
        {
            if (string.IsNullOrEmpty(url) || !seen.Add(url))
            {
                return;
            }

            var key = CdnHost.GetKey(url);
            candidates.Add(new(url, key, CdnHost.Classify(url), key.Length > 0 && isP2P(url)));
        }
    }
}
