// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Player;

internal enum ListeningKeyTarget
{
    Player,
    Drawer,
    Control,
}

/// <summary>
/// 记录每个窗口中被控件接管的按键，防止按下时关闭了弹层，松开时又触发播放器快捷键。
/// </summary>
internal sealed class PlayerWindowListeningKeys<TKey>(TKey escape) where TKey : notnull
{
    private readonly Dictionary<TKey, ListeningKeyTarget> _pressed = [];

    internal bool DeferKeyDown(TKey key, ListeningKeyTarget target, bool repeat)
    {
        // 自动重复不能把一次已交给控件的按键重新交给播放器。新的按下则覆盖失焦时丢失的 KeyUp。
        if (repeat && _pressed.TryGetValue(key, out var previous) && previous > target)
        {
            return true;
        }

        _pressed[key] = target;
        return target != ListeningKeyTarget.Player;
    }

    internal bool DeferKeyUp(TKey key, ListeningKeyTarget target, Func<bool> tryDismissLayer)
    {
        _pressed.Remove(key, out var previous);
        if (previous == ListeningKeyTarget.Control || target == ListeningKeyTarget.Control
            || (previous == ListeningKeyTarget.Drawer && target == ListeningKeyTarget.Player))
        {
            return true;
        }

        return EqualityComparer<TKey>.Default.Equals(key, escape)
            ? tryDismissLayer()
            : target == ListeningKeyTarget.Drawer;
    }
}
