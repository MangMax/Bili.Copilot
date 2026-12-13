// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>Each account has one listener. Releasing a replaced window must never restore an older one.</summary>
internal sealed class ListeningOwners<T> where T : class
{
    private readonly object _guest = new();
    private readonly Dictionary<object, T> _owners = new(ReferenceEqualityComparer.Instance);

    public T? Find(object? account) => _owners.GetValueOrDefault(account ?? _guest);

    public T? Replace(object? account, T player)
    {
        var previous = Find(account);
        _owners[account ?? _guest] = player;
        return ReferenceEquals(player, previous) ? null : previous;
    }

    public bool Remove(object? account, T player)
        => ReferenceEquals(Find(account), player) && _owners.Remove(account ?? _guest);
}
