// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// Picks the video part playback starts with. Pure selection logic: the part list is already
/// loaded, nothing is fetched here.
/// </summary>
internal static class VideoPartSelection
{
    /// <summary>
    /// A video's history belongs to one part. Other parts may be shorter than that position.
    /// </summary>
    public static double StartPosition(VideoPart part, PlayerProgress? history, double? requested, long? videoDuration)
    {
        var position = requested ?? (history is not null && history.Cid == part.Identifier.Id ? history.Progress : 0d);
        var duration = part.Duration > 0 ? part.Duration : videoDuration;
        return duration is > 0 && position >= duration - 5 ? 0d : position;
    }

    /// <summary>
    /// Picks the initial part. An explicit cid wins over the one-based part number a link asked for,
    /// which in turn wins over the part the viewing history points to. Anything missing or unknown
    /// falls back to the first part.
    /// </summary>
    /// <param name="parts">The parts of the video, in playback order.</param>
    /// <param name="preferredPartId">An explicit part cid, such as one selected inside the app.</param>
    /// <param name="preferredPartNumber">The one-based part number a link asked for (p=).</param>
    /// <param name="historyPartId">The part the viewing history points to, when history loading is on.</param>
    /// <returns>The part to start with, or null when the video has no parts.</returns>
    public static VideoPart? SelectInitialPart(
        IEnumerable<VideoPart>? parts,
        string? preferredPartId,
        int? preferredPartNumber,
        string? historyPartId)
    {
        var list = parts as IReadOnlyList<VideoPart> ?? parts?.ToArray();
        if (list is not { Count: > 0 })
        {
            return null;
        }

        if (list.Count == 1)
        {
            return list[0];
        }

        VideoPart? part = null;
        if (!string.IsNullOrEmpty(preferredPartId))
        {
            part = list.FirstOrDefault(p => p.Identifier.Id == preferredPartId);
        }

        if (part is null && preferredPartNumber is > 0)
        {
            // Parts arrive in playback order; when the server orders them differently from the
            // page numbers it reports, the matching page number still wins over the bare index.
            part = preferredPartNumber.Value <= list.Count ? list[preferredPartNumber.Value - 1] : null;
            part ??= list.FirstOrDefault(p => p.Index == preferredPartNumber.Value);
        }

        if (part is null && !string.IsNullOrEmpty(historyPartId))
        {
            part = list.FirstOrDefault(p => p.Identifier.Id == historyPartId);
        }

        return part ?? list.FirstOrDefault();
    }
}
