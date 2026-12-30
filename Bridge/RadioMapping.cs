// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;

internal static class RadioMapping
{
    public static bool IsWrite(string command) => command is "MAP11" or "MAP12" or "MAP21" or "MAP22";

    public static int Index(IReadOnlyDictionary<string, int> values)
    {
        if (!values.TryGetValue("MAP1", out int first) || !values.TryGetValue("MAP2", out int second)) { return -1; }
        return (first, second) switch { (1, 2) => 0, (2, 1) => 1, (1, 1) => 2, (2, 2) => 3, _ => -1 };
    }

    public static (int First, int Second) Pair(int index)
    {
        return index switch { 0 => (1, 2), 1 => (2, 1), 2 => (1, 1), 3 => (2, 2), _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    }
}

// Dispatcher-owned. MAP setters are silent and can be rejected during
// transmit/relay settling. Read before editing, verify each individual
// write, and stop on rejection. Never try to roll back by guessing.
internal sealed class MappingOperation
{
    private enum Phase { Idle, ReadBefore, Choose, Confirm, Settle, Verify }
    private Phase phase;
    private int target;
    private string key;
    private int wanted;
    private double settleUntil;
    private bool rejected;

    public bool Busy => phase != Phase.Idle;
    public string Message { get; private set; } = "Ready";

    public string[] Start(int index)
    {
        if (Busy || index < 0 || index > 3) { return Array.Empty<string>(); }
        target = index;
        rejected = false;
        phase = Phase.ReadBefore;
        Message = "Reading radio mapping…";
        return new[] { "?MAP1", "?MAP2" };
    }

    // Called only when all previous dispatcher commands have completed.
    // A 500 ms interval is a conservative configuration-only guard,
    // not a delay on TX changes or any other real-time operation.
    public string[] Service(double now, IReadOnlyDictionary<string, int> values)
    {
        switch (phase)
        {
            case Phase.Idle:
                return Array.Empty<string>();
            case Phase.ReadBefore:
                if (RadioMapping.Index(values) < 0)
                {
                    Finish("Radio mapping could not be read; no changes sent.");
                    return Array.Empty<string>();
                }
                phase = Phase.Choose;
                break;
            case Phase.Confirm:
                rejected = !values.TryGetValue(key, out int actual) || actual != wanted;
                settleUntil = now + 500;
                phase = Phase.Settle;
                Message = rejected ? "Mapping write rejected; reading actual mapping…" : "Waiting for mapping to settle…";
                return Array.Empty<string>();
            case Phase.Settle:
                if (now < settleUntil) { return Array.Empty<string>(); }
                if (rejected) { return Verify(); }
                phase = Phase.Choose;
                break;
            case Phase.Verify:
                Finish(!rejected && RadioMapping.Index(values) == target ?
                    "Radio mapping confirmed in RAM. Save to EEPROM to retain it." :
                    "Mapping not fully applied. Confirmed value shows the Mini's current mapping.");
                return Array.Empty<string>();
        }
        // Apply logical radio 1, then logical radio 2 if needed.
        var pair = RadioMapping.Pair(target);
        if (values["MAP1"] != pair.First) { key = "MAP1"; wanted = pair.First; }
        else if (values["MAP2"] != pair.Second) { key = "MAP2"; wanted = pair.Second; }
        else { return Verify(); }
        phase = Phase.Confirm;
        Message = "Applying radio mapping…";
        return new[] { key + wanted, "?" + key };
    }

    private string[] Verify()
    {
        phase = Phase.Verify;
        Message = "Verifying radio mapping…";
        return new[] { "?MAP1", "?MAP2" };
    }

    private void Finish(string message)
    {
        phase = Phase.Idle;
        Message = message;
    }

    public void Decline()
    {
        Finish("Mapping not completed. Refresh to read the Mini's current mapping.");
    }
}
