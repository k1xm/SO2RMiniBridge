// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;
using System.Linq;

// All protocol operations run on the dispatcher. Each batch must finish
// and pass readback validation before the next one can be produced.
// No file I/O, sleeping, periodic querying, or automatic rollback.
internal sealed class ConfigurationTransfer
{
    private sealed record Batch(string Message, string[] Writes, string[] Reads, IReadOnlyDictionary<string, int> Expected, int GuardMs);
    private readonly Dictionary<string, int> current = new();
    private IEnumerator<Batch> plan;
    private Batch batch;
    private int nextReply;
    private string failure;
    private double? waitUntil;
    private bool writesStarted;

    public bool Busy => plan != null;
    public bool Importing { get; private set; }
    public string Message { get; private set; } = "Ready";
    public ConfigurationBackup Result { get; private set; }
    public bool Succeeded { get; private set; }

    public bool Start(ConfigurationBackup backup = null, string firmware = ConfigurationBackup.SupportedFirmware)
    {
        if (Busy || string.IsNullOrWhiteSpace(firmware) || (backup != null && !backup.Validate(out _))) { return false; }
        current.Clear();
        Result = null;
        Succeeded = false;
        Importing = backup != null;
        batch = null;
        failure = null;
        waitUntil = null;
        writesStarted = false;
        Message = "Reading Mini configuration…";
        plan = Plan(backup, firmware).GetEnumerator();
        return true;
    }

    // Replies are exclusively panel responses and in dispatch order.
    public void Reply(string line)
    {
        if (!Busy || batch == null || nextReply >= batch.Reads.Length || line.StartsWith("$", StringComparison.Ordinal)) { return; }
        string name = batch.Reads[nextReply++];
        if (ConfigurationBackup.TryRead(name, line, out int value))
        {
            current[name] = value;
        }
        else
        {
            current.Remove(name);
            failure ??= "Invalid readback for " + name + ".";
        }
    }

    // Session calls this only when the core queue and response fence are idle.
    public string[] Service(double now)
    {
        if (!Busy) { return Array.Empty<string>(); }
        if (batch != null)
        {
            if (nextReply != batch.Reads.Length) { failure ??= "Incomplete readback."; }
            if (batch.Expected != null)
            {
                foreach (var pair in batch.Expected)
                {
                    if (!current.TryGetValue(pair.Key, out int actual) || actual != pair.Value)
                    {
                        failure ??= "Unexpected readback for " + pair.Key + ".";
                    }
                }
            }
            // Even when readback fails, allow the just-dispatched EEPROM
            // operation or relay change its normal settling interval.
            waitUntil ??= now + batch.GuardMs;
            if (now < waitUntil.Value) { return Array.Empty<string>(); }
            if (failure != null)
            {
                Fail(failure);
                return Array.Empty<string>();
            }
        }

        // A fully read table can still contain invalid breakpoint pairs.
        // The iterator validates those before generating dependent writes.
        try
        {
            if (!plan.MoveNext())
            {
                if (Busy)
                {
                    Succeeded = true;
                    Message = Importing ? "Configuration restored and checked." : "Configuration read complete.";
                    End();
                }
                return Array.Empty<string>();
            }
            batch = plan.Current;
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
            return Array.Empty<string>();
        }
        Message = batch.Message;
        nextReply = 0;
        waitUntil = null;
        failure = null;
        writesStarted |= batch.Writes.Length != 0;
        return batch.Writes.Concat(batch.Reads.Select(x => "?" + x)).ToArray();
    }

    public void Fail(string reason)
    {
        Message = Importing && writesStarted ? "Import stopped; some changes may remain. " + reason : reason;
        Succeeded = false;
        End();
    }

    private void End()
    {
        plan?.Dispose();
        plan = null;
        batch = null;
    }

    private IEnumerable<Batch> Plan(ConfigurationBackup backup, string firmware)
    {
        string[] all = ConfigurationBackup.Names;
        yield return new("Reading Mini configuration…", Array.Empty<string>(), all, null, 0);
        ConfigurationBackup before = ConfigurationBackup.FromFields(current, firmware);
        if (!before.Validate(out string error)) { throw new InvalidOperationException(error); }
        if (backup == null)
        {
            Result = before;
            yield break;
        }

        Dictionary<string, int> target = backup.Fields;

        // Finish mapping first, before touching custom EEPROM slots. MAP
        // needs a settled radio path and may silently be refused.
        foreach (string name in new[] { "MAP1", "MAP2" })
        {
            if (current[name] == target[name]) { continue; }
            yield return new("Restoring radio mapping…", new[] { ConfigurationBackup.Write(name, target[name]) },
                new[] { name }, new Dictionary<string, int> { [name] = target[name] }, 500);
        }

        string[] general = ConfigurationBackup.General.Where(name => name != "VPROFILE" && name != "VPSTART" &&
            name != "MAP1" && name != "MAP2").ToArray();
        yield return new("Restoring general settings…", general.Where(name => current[name] != target[name])
            .Select(name => ConfigurationBackup.Write(name, target[name])).ToArray(), general,
            Expected(target, general), 0);

        // VMSAVE copies active timing to a custom slot. There is no direct
        // arbitrary EEPROM write command. Verify active timing first, then
        // check the stored table. Skip slots whose contents already match.
        string[] activeNames = ConfigurationBackup.TableNames(null);
        for (int slot = 0; slot < 2; slot++)
        {
            string[] slotNames = ConfigurationBackup.TableNames(slot);
            if (slotNames.All(name => current[name] == target[name])) { continue; }
            var wanted = ConfigurationBackup.Table(target, slot);
            Dictionary<string, int> expectedActive = new();
            for (int i = 0; i < activeNames.Length; i++) { expectedActive[activeNames[i]] = target[slotNames[i]]; }
            yield return new("Preparing Custom " + (slot + 1) + "…",
                ProfileFields.Changes(ConfigurationBackup.Table(current, null), wanted), activeNames, expectedActive, 0);
            yield return new("Saving Custom " + (slot + 1) + "…", new[] { "VMSAVE" + slot }, slotNames,
                Expected(target, slotNames), 1500);
        }

        // Only VPSTART was read from the saved general record. VPSAVE
        // changes that selection using the previously saved general
        // settings; VSAVE would incorrectly persist the imported RAM.
        if (current["VPSTART"] != target["VPSTART"])
        {
            yield return new("Selecting startup profile…", new[] { ConfigurationBackup.Write("VPROFILE", target["VPSTART"]) },
                new[] { "VPROFILE" }, new Dictionary<string, int> { ["VPROFILE"] = target["VPSTART"] }, 0);
            yield return new("Saving startup profile…", new[] { "VPSAVE" }, new[] { "VPSTART" },
                Expected(target, new[] { "VPSTART" }), 1500);
        }

        // Loading a profile replaces RAM timings. Obtain that actual base,
        // then restore any temporary active edits without saving again.
        yield return new("Loading active profile…", new[] { ConfigurationBackup.Write("VPROFILE", target["VPROFILE"]) },
            new[] { "VPROFILE" }.Concat(activeNames).ToArray(),
            Expected(target, new[] { "VPROFILE" }), 0);
        yield return new("Restoring active profile…",
            ProfileFields.Changes(ConfigurationBackup.Table(current, null), ConfigurationBackup.Table(target, null)),
            activeNames, Expected(target, activeNames), 0);
        yield return new("Verifying configuration…", Array.Empty<string>(), all, target, 0);
        Result = ConfigurationBackup.FromFields(current, firmware);
    }

    private static Dictionary<string, int> Expected(IReadOnlyDictionary<string, int> fields, IEnumerable<string> names)
    {
        return names.ToDictionary(name => name, name => fields[name]);
    }
}
