// Copyright (c) Richasy. All rights reserved.

using System;
using System.Collections.Concurrent;

namespace Richasy.Danmaku;

internal sealed class CoreResourceHost
{
    private static readonly ConcurrentDictionary<CoreResourceHost, byte> Hosts = new ConcurrentDictionary<CoreResourceHost, byte>();

    private readonly object gate = new object();

    private CoreResourceOwner active;

    private bool faulted;

    internal int RootCount
    {
        get
        {
            lock (gate)
            {
                return active != null ? 1 : 0;
            }
        }
    }

    internal bool Faulted
    {
        get
        {
            lock (gate)
            {
                return faulted;
            }
        }
    }

    internal void Register(CoreResourceOwner owner)
    {
        lock (gate)
        {
            if (faulted || active != null)
            {
                faulted = true;
                throw new InvalidOperationException("Host resource admission is closed");
            }

            active = owner;
            Hosts.TryAdd(this, 0);
        }
    }

    internal void Fault()
    {
        lock (gate)
        {
            faulted = true;
        }
    }

    internal void Retire(CoreResourceOwner owner)
    {
        lock (gate)
        {
            if (active == owner)
            {
                active = null;
            }

            if (!faulted)
            {
                Hosts.TryRemove(this, out var _);
            }
        }
    }
}
