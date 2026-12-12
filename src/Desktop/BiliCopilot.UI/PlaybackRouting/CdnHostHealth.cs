// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.PlaybackRouting;

/// <summary>
/// Remembers, for this app session only, which hosts failed and when.
/// </summary>
internal sealed class CdnHostHealth
{
    private readonly Lock _sync = new();
    private readonly Dictionary<string, DateTimeOffset> _failures = new(StringComparer.Ordinal);

    /// <summary>
    /// The record shared by every player of this app session.
    /// </summary>
    public static CdnHostHealth Session { get; } = new();

    public void ReportFailure(string hostKey, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(hostKey))
        {
            return;
        }

        lock (_sync)
        {
            _failures[hostKey] = now;
        }
    }

    public bool IsCoolingDown(string hostKey, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(hostKey))
        {
            return false;
        }

        lock (_sync)
        {
            if (!_failures.TryGetValue(hostKey, out var failed))
            {
                return false;
            }

            if (now - failed < PlaybackNetworkPolicy.HostFailureCooldown)
            {
                return true;
            }

            _failures.Remove(hostKey);
            return false;
        }
    }
}
