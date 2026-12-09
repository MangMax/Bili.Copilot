// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Services.AppLinks;

/// <summary>A single, in-memory protocol mailbox. UI wakeups never retain activation payloads.</summary>
internal sealed class AppLinkActivationGate
{
    private readonly object _sync = new();
    private readonly List<(object Root, bool NavigationComplete)> _roots = [];
    private AppLinkResolution? _pending;
    private long _version;
    private bool _ready;
    private bool _closed;

    internal AppLinkCapture Capture(string? address)
    {
        lock (_sync)
        {
            var resolution = TextLinkResolver.ResolveAppLink(address);
            if (!resolution.IsValid || _closed)
            {
                // 被丢弃的激活没有用户可识别的目标，不得取代信箱中等待派发的有效激活，
                // 也不得作废正在派发的请求：只有真实的新意图才能替换旧意图。
                return new(resolution.Kind, "dropped", null);
            }

            var superseded = _pending?.Kind;
            _pending = resolution;
            _version++;
            return new(resolution.Kind, "pending", superseded);
        }
    }

    internal bool HasPending
    {
        get { lock (_sync) return _pending is not null; }
    }

    internal bool CanDispatchPending
    {
        get { lock (_sync) return CanDispatch && _pending is not null; }
    }

    internal void UpdateReadiness(bool signedIn, bool initialLoading, bool closed, bool currentMainRoot)
    {
        lock (_sync)
        {
            _closed = closed;
            _ready = signedIn && !initialLoading && !closed && currentMainRoot;
            if (closed)
            {
                _pending = null;
                _version++;
            }
        }
    }

    internal void BeginRoot(object owner)
    {
        lock (_sync)
        {
            if (IndexOfRoot(owner) is { } existing)
            {
                // 重复加载同一根不重置其导航完成态；存在更晚的根时重新提名为当前根.
                if (existing != _roots.Count - 1)
                {
                    var entry = _roots[existing];
                    _roots.RemoveAt(existing);
                    _roots.Add(entry);
                    _ready = false;
                }

                return;
            }

            _roots.Add((owner, false));
            _ready = false;
        }
    }

    internal void CompleteNavigation(object owner)
    {
        lock (_sync)
        {
            if (IndexOfRoot(owner) is { } index)
            {
                _roots[index] = (owner, true);
            }
        }
    }

    internal void RetireRoot(object owner)
    {
        lock (_sync)
        {
            if (IndexOfRoot(owner) is not { } index)
            {
                return;
            }

            // 当前根退役时回退到次近的存活根，而不是停摆：根的导航完成态逐根记录，
            // 回退后即恢复派发能力。退役根时代的在途请求因根引用失配自然作废，
            // 更早根时代的请求在其根重新成为当前根后恢复有效——用户意图并未改变.
            _roots.RemoveAt(index);
            if (index == _roots.Count)
            {
                _ready = false;
            }
        }
    }

    internal AppLinkDispatch? TakePending()
    {
        lock (_sync)
        {
            if (!CanDispatch || _pending is not { } resolution)
            {
                return null;
            }

            _pending = null;
            return new(resolution, CurrentRoot, _version);
        }
    }

    internal bool TryConsume(AppLinkDispatch request)
    {
        lock (_sync)
        {
            if (request.Consumed)
            {
                return false;
            }

            request.Consumed = true;
            return IsCurrentCore(request);
        }
    }

    internal bool IsCurrent(AppLinkDispatch request)
    {
        lock (_sync) return IsCurrentCore(request);
    }

    internal bool DropPending()
    {
        lock (_sync)
        {
            var hadPending = _pending is not null;
            _pending = null;
            _version++;
            return hadPending;
        }
    }

    private object CurrentRoot => _roots[^1].Root;

    private bool CanDispatch => _ready && _roots.Count > 0 && _roots[^1].NavigationComplete;

    private bool IsCurrentCore(AppLinkDispatch request)
        => CanDispatch && request.Version == _version && ReferenceEquals(request.Root, CurrentRoot);

    private int? IndexOfRoot(object owner)
    {
        for (var index = 0; index < _roots.Count; index++)
        {
            if (ReferenceEquals(_roots[index].Root, owner))
            {
                return index;
            }
        }

        return null;
    }
}

internal sealed record AppLinkCapture(string Kind, string Result, string? SupersededKind);

internal sealed class AppLinkDispatch(AppLinkResolution resolution, object root, long version)
{
    internal AppLinkResolution Resolution { get; } = resolution;

    internal object Root { get; } = root;

    internal long Version { get; } = version;

    internal bool Consumed { get; set; }
}
