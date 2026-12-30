// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;

// One confirmed write/readback at a time. The UI can replace the pending
// target or accumulate wheel increments without building a serial backlog.
// Accessed by the UI thread and the Mini dispatcher, never by the keyer.
internal sealed class ManualSpeedQueue
{
    private readonly object sync = new();
    private int? pending;
    private int? inFlight;

    public bool InFlight { get { lock (sync) { return inFlight.HasValue; } } }
    public int? Target { get { lock (sync) { return pending ?? inFlight; } } }

    public bool Set(int value, int minimum, int maximum)
    {
        if (minimum < 5 || maximum > 99 || minimum > maximum || value < minimum || value > maximum)
        {
            return false;
        }
        lock (sync)
        {
            pending = value;
            return true;
        }
    }

    public bool Adjust(int delta, Func<int> current, int minimum, int maximum)
    {
        if (minimum < 5 || maximum > 99 || minimum > maximum || delta == 0)
        {
            return false;
        }
        lock (sync)
        {
            int start = pending ?? inFlight ?? current();
            int target = (int)Math.Clamp((long)start + delta, minimum, maximum);
            if (target == start) { return false; }
            pending = target;
            return true;
        }
    }

    public bool TryTake(out int target)
    {
        lock (sync)
        {
            target = 0;
            if (inFlight.HasValue || !pending.HasValue) { return false; }
            target = pending.Value;
            inFlight = target;
            pending = null;
            return true;
        }
    }

    public void Complete(bool confirmed)
    {
        lock (sync)
        {
            if (!confirmed || pending == inFlight) { pending = null; }
            inFlight = null;
        }
    }

    public void DropPending()
    {
        lock (sync) { pending = null; }
    }
}
