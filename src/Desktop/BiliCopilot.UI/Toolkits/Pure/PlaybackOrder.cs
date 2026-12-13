// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// One player keeps the same permutation while hints, buttons and automatic playback
/// query the queue. Store IDs, not media objects, since every part reloads the video.
/// </summary>
internal sealed class PlaybackOrder
{
    internal const int Sequential = 0;
    internal const int Shuffle = 1;
    internal const int RepeatAll = 2;

    private string[] _source = [];
    private string[] _shuffled = [];

    public void Reset()
    {
        _source = [];
        _shuffled = [];
    }

    public T? Adjacent<T>(IReadOnlyList<T> items, Func<T, string> key, string? current, int offset, int mode)
        where T : class
    {
        if (items.Count == 0 || string.IsNullOrEmpty(current))
            return null;

        var index = 0;
        while (index < items.Count && key(items[index]) != current)
            index++;
        if (index == items.Count)
            return null;

        if (mode == Shuffle)
        {
            if (!_source.SequenceEqual(items.Select(key)))
            {
                _source = items.Select(key).ToArray();
                _shuffled = (string[])_source.Clone();
                (_shuffled[0], _shuffled[index]) = (_shuffled[index], _shuffled[0]);
                Random.Shared.Shuffle(_shuffled.AsSpan(1));
            }

            var target = Array.IndexOf(_shuffled, current) + offset;
            return target >= 0 && target < _shuffled.Length
                ? items[Array.IndexOf(_source, _shuffled[target])]
                : null;
        }

        index += offset;
        if (mode == RepeatAll)
            index = (index % items.Count + items.Count) % items.Count;

        return index >= 0 && index < items.Count ? items[index] : null;
    }
}
