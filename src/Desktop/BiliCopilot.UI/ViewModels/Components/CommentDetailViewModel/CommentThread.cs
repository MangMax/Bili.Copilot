// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.BiliKernel.Models.Comment;

namespace BiliCopilot.UI.ViewModels.Components;

internal sealed class CommentThread(string rootId)
{
    private readonly Dictionary<string, CommentInformation> _items = [];
    private readonly HashSet<long> _seenOffsets = [0];
    private readonly HashSet<string> _details = [];
    private HashSet<string>? _previous;

    public CommentThread BeginRefresh()
    {
        var next = new CommentThread(rootId) { _previous = [.. _items.Keys] };
        foreach (var pair in _items)
        {
            next._items.Add(pair.Key, pair.Value);
        }

        return next;
    }

    public bool IsComplete { get; private set; }

    public int Count => _items.Count;

    public string? BranchOf(string id) => _items.TryGetValue(id, out var item) ? FindBranch(item) : null;

    public bool Contains(string id) => _items.ContainsKey(id);

    public long Offset { get; private set; }

    public bool CanLoadMore { get; private set; } = true;

    public IEnumerable<CommentInformation> Items => _items.Values;

    public static bool IsUploader(long upMid, string userId)
        => upMid > 0 && long.TryParse(userId, out var mid) && upMid == mid;

    public void AddPage(CommentView page)
    {
        AddReplies(page.Comments ?? [], true);
        IsComplete = page.IsEnd;

        // A stalled cursor is not an authoritative end of the refresh.
        if (IsComplete && _previous is not null)
        {
            foreach (var id in _previous)
            {
                _items.Remove(id);
            }

            _previous = null;
        }

        Offset = page.NextOffset;
        CanLoadMore = !page.IsEnd && _seenOffsets.Add(Offset);
    }

    public void AddReplies(IEnumerable<CommentInformation> replies, bool detail = false)
    {
        foreach (var reply in replies)
        {
            if (reply.Id == rootId || !IsId(reply.Id) || (IsId(reply.RootId) && reply.RootId != rootId))
            {
                continue;
            }

            _previous?.Remove(reply.Id);
            // Nested previews must not overwrite a flat detail record.
            if (detail || (!_details.Contains(reply.Id) &&
                (!_items.TryGetValue(reply.Id, out var existing) || (!IsId(existing.ParentId) && IsId(reply.ParentId)))))
            {
                _items[reply.Id] = reply;
            }

            if (detail)
            {
                _details.Add(reply.Id);
            }

            AddReplies(reply.Replies);
        }
    }

    public bool IsNested(CommentInformation item)
        => IsId(item.ParentId) && item.ParentId != rootId && item.ParentId != item.Id;

    public ReplyReference? GetReplyPrefix(CommentInformation item)
    {
        if (!IsNested(item) || !_items.TryGetValue(item.ParentId, out var parent)
            || !IsId(parent.User.User.Id) || string.IsNullOrWhiteSpace(parent.User.User.Name))
        {
            return null;
        }

        // Never guess a shortened nickname or consume an ordinary mention in the body.
        var mention = "@" + parent.User.User.Name;
        var text = item.Content.Text;
        var prefix = text.StartsWith("回复 ", StringComparison.Ordinal) ? "回复 " + mention : "回复" + mention;
        if (!text.StartsWith(prefix, StringComparison.Ordinal) || text.Length <= prefix.Length
            || text[prefix.Length] is not ('：' or ':'))
        {
            return null;
        }

        if (item.Content.Links?.Any(link => link.Kind == TextLinkKind.Mention && link.Text == mention
            && link.Target != parent.User.User.Id) == true)
        {
            return null;
        }

        return new(text[..(prefix.Length + 1)], parent.User.User);
    }

    public string FindBranch(CommentInformation item)
    {
        // Flat pages may contain descendants before their parents, or omit deleted parents.
        for (var remaining = _items.Count; remaining > 0; remaining--)
        {
            if (!IsNested(item))
            {
                return item.Id;
            }

            if (!_items.TryGetValue(item.ParentId, out var parent))
            {
                return item.ParentId;
            }

            item = parent;
        }

        // Malformed cycles still need a stable, isolated entry.
        var key = item.Id;
        var current = _items[item.ParentId];
        while (current.Id != item.Id)
        {
            if (string.CompareOrdinal(current.Id, key) < 0)
            {
                key = current.Id;
            }

            current = _items[current.ParentId];
        }

        return key;
    }

    private static bool IsId(string id) => long.TryParse(id, out var value) && value > 0;
}
