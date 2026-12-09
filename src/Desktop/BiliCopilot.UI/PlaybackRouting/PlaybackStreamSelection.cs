// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// The addresses a media source was served with. It is immutable and may be read on any thread.
/// </summary>
/// <param name="Video">The video address in use; null when the media has no video stream.</param>
/// <param name="Audio">The audio address in use; null when the media has no separate audio stream.</param>
/// <param name="VideoRemaining">Video addresses that were not tried for this media yet.</param>
/// <param name="AudioRemaining">Audio addresses that were not tried for this media yet.</param>
/// <param name="Quality">The id of the video quality.</param>
/// <param name="VideoBandwidth">The bandwidth of the video stream, in bits per second.</param>
/// <param name="AudioBandwidth">The bandwidth of the audio stream, in bits per second.</param>
/// <param name="StandardAudioBandwidth">
/// The bandwidth of the best non-premium audio stream, in bits per second. Dolby and Hi-Res tracks
/// are premium audio: their extra bandwidth must not count against the video quality.
/// </param>
/// <param name="Deadline">The earliest time one of the two URLs stops working; null when unknown.</param>
internal sealed record PlaybackStreamSelection(
    StreamCandidate? Video,
    StreamCandidate? Audio,
    int VideoRemaining,
    int AudioRemaining,
    int Quality,
    int VideoBandwidth,
    int AudioBandwidth,
    int StandardAudioBandwidth,
    DateTimeOffset? Deadline);
