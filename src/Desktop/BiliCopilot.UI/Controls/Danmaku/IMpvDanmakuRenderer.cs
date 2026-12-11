// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Danmaku;

/// <summary>
/// The panel-facing surface of the mpv/libass embedded danmaku renderer. Every
/// method is thread-safe and cheap to call from the UI thread; all native work is
/// queued inside the implementation. Kept interface-shaped so the headless panel
/// tests can substitute a recording double without the mpv kernel types.
/// </summary>
internal interface IMpvDanmakuRenderer : IAsyncDisposable
{
    /// <summary>Gets a value indicating whether asynchronous disposal finished.</summary>
    bool IsDisposed { get; }

    /// <summary>Replaces the timeline item pool and rebuilds immediately.</summary>
    void SetItems(MpvAssDanmakuItem[] items);

    /// <summary>Signals that a file is loaded and rebuilds.</summary>
    void NotifyReady();

    /// <summary>Applies a style snapshot with debounced rebuilding.</summary>
    void SetStyle(MpvAssDanmakuStyle style, int delay = 300);

    /// <summary>Adds one realtime danmaku with its own debounce tier.</summary>
    void AddRealtime(MpvAssDanmakuItem item);

    /// <summary>Cancels pending builds and marks the committed track stale.</summary>
    void Invalidate();

    /// <summary>Shows or hides the secondary subtitle track and gates rebuilds.</summary>
    void SetVisible(bool visible);

    /// <summary>Removes every item and the committed track.</summary>
    void Clear();

    /// <summary>Drains pending native work before a media transition.</summary>
    Task SuspendAsync();
}
