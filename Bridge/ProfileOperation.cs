// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal sealed record ProfileField(int Id, string Label, int Min, int Max, string[] Choices = null, bool Breakpoint = false)
{
    public string Name => "VMP" + Id.ToString("D2", CultureInfo.InvariantCulture);
    public bool Valid(int value) => value >= Min && value <= Max && (!Breakpoint || value == 0 || value >= 5);
    public bool TryRead(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && Valid(value);
    public string Write(int value) => Name + value.ToString(CultureInfo.InvariantCulture);
}

// Mirror the dev9 firmware's generic profile table, not the legacy
// paddle timing codes. All fields are decimal, including signed offsets.
internal static class ProfileFields
{
    public static readonly string[] Transitions = { "Dit → Dit", "Dit → Dah", "Dah → Dit", "Dah → Dah" };
    public static readonly ProfileField[] All = Create();

    private static ProfileField[] Create()
    {
        List<ProfileField> fields = new()
        {
            new(0, "Switchpoint (%)", 10, 90),
            new(1, "Iambic A cancellation", 0, 1, new[] { "Both released", "Release of entry squeeze" }),
            new(2, "Squeeze retention", 0, 1, new[] { "Off", "On" })
        };
        for (int t = 0; t < 4; t++)
        {
            int b = 10 + t * 14;
            fields.Add(new(b, "First breakpoint (WPM)", 0, 99, Breakpoint: true));
            fields.Add(new(b + 1, "Second breakpoint (WPM)", 0, 99, Breakpoint: true));
            for (int r = 0; r < 3; r++)
            {
                int f = b + 2 + r * 4;
                fields.Add(new(f, "Memory rule", 0, 3, new[] { "None", "Held after threshold", "Press after threshold", "Early press / late held" }));
                fields.Add(new(f + 1, "Reference", 0, 4, new[] { "Nominal dit", "Key-down", "Gap (from gap start)", "Element + gap", "Switchpoint" }));
                fields.Add(new(f + 2, "Percent", 0, 400));
                fields.Add(new(f + 3, "Offset (100 µs)", -32768, 32767));
            }
        }
        return fields.ToArray();
    }

    // Presentation only. Match the firmware's independent breakpoint
    // enable rules, including a high region with the first disabled.
    public static string[] SpeedRegions(int first, int second)
    {
        if ((first != 0 && (first < 5 || first > 99)) ||
            (second != 0 && (second < 5 || second > 99)) ||
            (first != 0 && second != 0 && first >= second))
        {
            return new[] { "Invalid", "Invalid", "Invalid" };
        }

        string DisplayRange(int low, int high)
        {
            if (low > high) { return "Not used"; }
            if (low == 5 && high == 99) { return "All speeds"; }
            return low == high ? low + " WPM" : low + "–" + high + " WPM";
        }

        int lowEnd = first != 0 ? first - 1 : second != 0 ? second - 1 : 99;
        int middleEnd = second != 0 ? second - 1 : 99;
        return new[]
        {
            DisplayRange(5, lowEnd),
            first == 0 ? "Not used" : DisplayRange(first, middleEnd),
            second == 0 ? "Not used" : DisplayRange(second, 99)
        };
    }

    public static bool IsWrite(string command)
    {
        if (command == "VMSAVE0" || command == "VMSAVE1" || command == "VPSAVE") { return true; }
        foreach (ProfileField f in All)
        {
            if (command.StartsWith(f.Name, StringComparison.Ordinal) &&
                f.TryRead(command.Substring(f.Name.Length), out int value) && command == f.Write(value))
            {
                return true;
            }
        }
        return false;
    }

    public static bool Validate(IReadOnlyDictionary<int, int> values, out string error)
    {
        foreach (ProfileField f in All)
        {
            if (!values.TryGetValue(f.Id, out int value) || !f.Valid(value))
            {
                error = f.Label + " is missing or out of range.";
                return false;
            }
        }
        for (int t = 0; t < 4; t++)
        {
            int b = 10 + t * 14;
            if (values[b] != 0 && values[b + 1] != 0 && values[b] >= values[b + 1])
            {
                error = Transitions[t] + ": first breakpoint must be less than second (or one must be disabled).";
                return false;
            }
        }
        error = "";
        return true;
    }

    // Set only changed fields. Firmware checks the other breakpoint on
    // each write, so both intermediate and final pairs must be valid.
    public static string[] Changes(IReadOnlyDictionary<int, int> before, IReadOnlyDictionary<int, int> after)
    {
        if (!Validate(before, out _) || !Validate(after, out _))
        {
            throw new ArgumentException("Invalid profile.");
        }
        List<string> commands = new();
        foreach (ProfileField f in All)
        {
            int id = f.Id;
            if (id >= 10 && (id - 10) % 14 == 0)
            {
                ProfileField second = All.First(x => x.Id == id + 1);
                bool secondFirst = after[id] != 0 && before[id + 1] != 0 && after[id] >= before[id + 1];
                if (secondFirst)
                {
                    Add(second);
                    Add(f);
                }
                else
                {
                    Add(f);
                    Add(second);
                }
            }
            else if (id < 10 || (id - 10) % 14 != 1)
            {
                Add(f);
            }
        }
        return commands.ToArray();

        void Add(ProfileField f)
        {
            if (before[f.Id] != after[f.Id]) { commands.Add(f.Write(after[f.Id])); }
        }
    }
}

internal sealed record ProfileSnapshot(int Revision, bool Busy, int? Selected, int? Startup, IReadOnlyDictionary<int, int> Values, bool? MatchesStored, string Message)
{
    public static ProfileSnapshot Empty => new(0, false, null, null, new Dictionary<int, int>(), null, "Not read");
}

// One operation at a time, owned by the Mini dispatcher. Replies arrive
// only for panel queries, in dispatch order. Stored and active names can
// share a prefix, so interpret each reply against the exact outstanding name.
internal sealed class ProfileOperation
{
    private readonly Queue<(string Name, ProfileField Field)> pending = new();
    private Dictionary<int, int> active = new();
    private Dictionary<int, int> readback = new();
    private Dictionary<int, int> stored = new();
    private ProfileField[] editedFields = Array.Empty<ProfileField>();
    private IReadOnlyDictionary<int, int> expected;
    private int? selected;
    private int? startup;
    private int? expectedStartup;
    private int? expectedSelection;
    private bool saving;
    private bool savingStartup;
    private bool loading;
    private bool readingStored;
    private bool editing;
    private int? savingSlot;
    private bool? matchesStored;
    private bool incomplete;
    private double? saveUntil;
    private int revision;
    private string message = "Not read";

    public bool Busy { get; private set; }
    public ProfileSnapshot Snapshot => new(revision, Busy, selected, startup, new Dictionary<int, int>(active), matchesStored, message);

    // Reset replaces both stored custom tables and the active profile.
    // Never compare or edit against the old cached baseline afterwards.
    public void Invalidate()
    {
        if (Busy) { throw new InvalidOperationException("Profile operation is still active."); }
        active.Clear();
        stored.Clear();
        readback.Clear();
        selected = startup = null;
        matchesStored = null;
        message = "Not read";
        revision++;
    }

    public string[] StartRead(int? load = null, IReadOnlyDictionary<int, int> target = null)
    {
        if (Busy || (load.HasValue && (load.Value < 0 || load.Value > 6))) { return Array.Empty<string>(); }
        string[] writes = target == null ? Array.Empty<string>() : ProfileFields.Changes(active, target);
        Begin();
        expected = target == null ? null : target.ToDictionary(x => x.Key, x => x.Value);
        expectedSelection = load ?? (target != null ? selected : null);
        expectedStartup = (load.HasValue || target != null) ? startup : null;
        loading = load.HasValue;
        message = load.HasValue ? "Loading profile…" : target != null ? "Applying and checking profile…" : "Reading profile…";
        List<string> commands = new(writes);
        if (load.HasValue) { commands.Add("VPROFILE" + load.Value.ToString(CultureInfo.InvariantCulture)); }
        pending.Enqueue(("VPROFILE", null));
        commands.Add("?VPROFILE");
        pending.Enqueue(("VPSTART", null));
        commands.Add("?VPSTART");
        QueueFields(commands, null);
        return commands.ToArray();
    }

    // Live adjustment: the selected profile's baseline was read on
    // open/select/reload. Re-read only the RAM fields we write, so a
    // single edit needs two commands rather than 120 queries.
    public string[] StartEdit(IReadOnlyDictionary<int, int> target)
    {
        if (Busy || !selected.HasValue || !ProfileFields.Validate(active, out _) || !ProfileFields.Validate(target, out _))
        {
            return Array.Empty<string>();
        }
        string[] writes = ProfileFields.Changes(active, target);
        if (writes.Length == 0) { return writes; }
        Begin();
        editing = true;
        expected = target.ToDictionary(x => x.Key, x => x.Value);
        editedFields = ProfileFields.All.Where(f => active[f.Id] != target[f.Id]).ToArray();
        message = "Updating RAM timing…";
        List<string> commands = new(writes);
        foreach (ProfileField f in editedFields)
        {
            pending.Enqueue((f.Name, f));
            commands.Add("?" + f.Name);
        }
        return commands.ToArray();
    }

    public string[] StartSave(int slot)
    {
        if (Busy || slot < 0 || slot > 1 || !ProfileFields.Validate(active, out _)) { return Array.Empty<string>(); }
        Begin();
        saving = true;
        savingSlot = slot;
        expected = new Dictionary<int, int>(active);
        message = "Saving custom profile…";
        List<string> commands = new() { "VMSAVE" + slot.ToString(CultureInfo.InvariantCulture) };
        QueueFields(commands, slot);
        return commands.ToArray();
    }

    // Save the profile ID only; no custom timing or general settings are saved.
    public string[] StartSaveStartup()
    {
        if (Busy || !selected.HasValue || !startup.HasValue || !ProfileFields.Validate(active, out _))
        {
            return Array.Empty<string>();
        }
        Begin();
        savingStartup = true;
        expectedStartup = selected;
        message = "Saving startup profile…";
        pending.Enqueue(("VPSTART", null));
        return new[] { "VPSAVE", "?VPSTART" };
    }

    private void Begin()
    {
        Busy = true;
        incomplete = false;
        loading = saving = savingStartup = readingStored = editing = false;
        editedFields = Array.Empty<ProfileField>();
        savingSlot = null;
        expected = null;
        expectedSelection = null;
        expectedStartup = null;
        saveUntil = null;
        readback = new Dictionary<int, int>();
    }

    private void QueueFields(List<string> commands, int? profileId)
    {
        foreach (ProfileField f in ProfileFields.All)
        {
            string name = profileId.HasValue ? "VMP" + profileId.Value.ToString("D2", CultureInfo.InvariantCulture) + f.Id.ToString("D2", CultureInfo.InvariantCulture) : f.Name;
            pending.Enqueue((name, f));
            commands.Add("?" + name);
        }
    }

    public void Reply(string line)
    {
        if (!Busy || pending.Count == 0) { return; }
        var next = pending.Peek();
        if (line != "?" + next.Name && !line.StartsWith(next.Name, StringComparison.Ordinal)) { return; }
        pending.Dequeue();
        if (next.Field == null)
        {
            if (next.Name == "VPSTART")
            {
                startup = line.Length == 8 && line[7] >= '0' && line[7] <= '6' ? line[7] - '0' : null;
                incomplete |= !startup.HasValue || (expectedStartup.HasValue && startup != expectedStartup);
            }
            else
            {
                selected = PanelSettings.Profile.TryRead(line, out int id) ? id : null;
                incomplete |= !selected.HasValue || (expectedSelection.HasValue && selected != expectedSelection);
            }
        }
        else if (line.StartsWith(next.Name, StringComparison.Ordinal) &&
            next.Field.TryRead(line.Substring(next.Name.Length), out int value))
        {
            readback[next.Field.Id] = value;
            if (expected != null && !readingStored)
            {
                incomplete |= !expected.TryGetValue(next.Field.Id, out int wanted) || value != wanted;
            }
        }
        else
        {
            incomplete = true;
        }
    }

    public void Dispatched(string command, double now)
    {
        if (Busy && ((saving && command.StartsWith("VMSAVE", StringComparison.Ordinal)) ||
            (savingStartup && command == "VPSAVE")))
        {
            saveUntil = now + 1500;
        }
    }

    // A comparison is meaningful only when both complete tables were read.
    // Compare all fields, not just the values that happen to be in use at
    // the current sending speed.
    private static bool? CompareStored(IReadOnlyDictionary<int, int> ram, IReadOnlyDictionary<int, int> stored)
    {
        if (!ProfileFields.Validate(ram, out _) || !ProfileFields.Validate(stored, out _))
        {
            return null;
        }
        return ProfileFields.All.All(f => ram[f.Id] == stored[f.Id]);
    }

    public string[] Service(double now)
    {
        if (!Busy || pending.Count != 0 || (saveUntil.HasValue && now < saveUntil.Value))
        {
            return Array.Empty<string>();
        }
        if (editing)
        {
            // Publish readback, never the requested values. An omitted
            // or malformed reply leaves that field unknown; require a
            // full read before another edit or save in that case.
            foreach (ProfileField f in editedFields)
            {
                if (readback.TryGetValue(f.Id, out int value))
                {
                    active[f.Id] = value;
                }
                else
                {
                    active.Remove(f.Id);
                }
            }
            incomplete |= !ProfileFields.Validate(active, out _);
            matchesStored = CompareStored(active, stored);
        }
        else if (!saving && !savingStartup && !readingStored)
        {
            active = readback;
            incomplete |= !ProfileFields.Validate(active, out _);
            if (selected.HasValue)
            {
                // Read the actual selected factory/custom profile. There
                // are no writes, and the destination ID comes from the
                // Mini, not from a cached or requested selection.
                readingStored = true;
                readback = new Dictionary<int, int>();
                message = "Comparing RAM with saved profile…";
                List<string> commands = new();
                QueueFields(commands, selected.Value);
                return commands.ToArray();
            }
            stored.Clear();
            matchesStored = null;
        }
        if (readingStored)
        {
            stored = readback;
            matchesStored = CompareStored(active, stored);
            incomplete |= !matchesStored.HasValue || (loading && matchesStored != true);
        }
        else if (saving && savingSlot == selected)
        {
            // Saving over the active custom slot changes its baseline,
            // whereas saving to any other slot does not.
            stored = readback;
            matchesStored = CompareStored(active, stored);
        }
        if (!savingStartup && !editing)
        {
            incomplete |= !ProfileFields.Validate(readback, out _);
        }
        incomplete |= (saving || savingStartup) && !saveUntil.HasValue;
        message = incomplete ? "Profile not fully confirmed by Mini." :
            saving ? "Custom slot readback matches. Save request and settling time complete." :
            savingStartup ? "Startup selection saved." :
            loading ? "Profile loaded into RAM." : editing ? "Timing updated in RAM." : expected != null ? "Profile applied to RAM." : "Ready";
        Busy = false;
        revision++;
        return Array.Empty<string>();
    }
}
