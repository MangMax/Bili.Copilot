// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.RegularExpressions;

namespace BiliCopilot.UI.Toolkits;

internal sealed class ListeningSongRule
{
    private readonly Regex _regex;
    private readonly bool _named;

    public ListeningSongRule(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 256)
        {
            throw new ArgumentException(nameof(pattern));
        }

        _regex = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        _named = _regex.GroupNumberFromName("title") > 0;
        if (!_named && _regex.GetGroupNumbers().Length < 2)
        {
            throw new ArgumentException(nameof(pattern));
        }
    }

    public string? Extract(string name)
    {
        if (name.Length > 512)
        {
            return null;
        }

        var match = _regex.Match(name);
        var title = (_named ? match.Groups["title"] : match.Groups[1]).Value.Trim();
        var artist = match.Groups["artist"].Value.Trim();
        var query = $"{title} {artist}".Trim();
        return title.Length == 0 || query.Length > 200 ? null : query;
    }

    public static string? TryExtract(string pattern, string title)
    {
        try
        {
            return string.IsNullOrEmpty(pattern) ? null : new ListeningSongRule(pattern).Extract(title);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            return null;
        }
    }
}
