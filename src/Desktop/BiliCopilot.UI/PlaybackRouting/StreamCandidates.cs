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

