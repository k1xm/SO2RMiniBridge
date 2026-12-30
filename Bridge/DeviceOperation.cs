// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;

// Dispatcher-owned progress for the settings dialog. Only the matching
// panel query responses complete a read; logger activity is independent.
internal sealed class DeviceOperation
{
    private readonly HashSet<string> pending = new();
    private readonly Dictionary<string, int> expected = new();
    private bool applying;
    private bool incomplete;
    private bool saving;
    private bool saveFence;
    private double? saveUntil;

    public bool Busy => pending.Count != 0 || saving;
    public int Revision { get; private set; }
    public string Message { get; private set; } = "Ready";

    public bool StartRefresh()
    {
        if (Busy) { return false; }
        incomplete = false;
        applying = false;
        expected.Clear();
        foreach (DeviceSetting setting in PanelSettings.All)
        {
            pending.Add(setting.Name);
        }
        Message = "Reading device settings…";
        return true;
    }

    public bool StartApply(DeviceSetting setting, int value) => StartApply(new[] { (setting, value) });

    public bool StartApply((DeviceSetting Setting, int Value)[] changes)
    {
        if (Busy || changes.Length == 0) { return false; }
        incomplete = false;
        applying = true;
        expected.Clear();
        foreach (var change in changes)
        {
            expected[change.Setting.Name] = change.Value;
            pending.Add(change.Setting.Name);
        }
        Message = "Reading back changes…";
        return true;
    }

    public bool StartSave()
    {
        if (Busy) { return false; }
        saving = true;
        saveFence = false;
        saveUntil = null;
        Message = "Saving…";
        return true;
    }

    public void Reject(string reason)
    {
        if (!Busy) { Message = reason; }
    }

    public void CompleteMaintenance(string result)
    {
        if (Busy) { return; }
        Message = result;
        Revision++;
    }

    public void SettingReply(DeviceSetting setting, int? value)
    {
        if (!pending.Remove(setting.Name)) { return; }
        incomplete |= !value.HasValue;
        if (expected.TryGetValue(setting.Name, out int target))
        {
            incomplete |= value != target;
        }
        if (pending.Count == 0)
        {
            Message = incomplete ? (applying ? "Setting not confirmed by Mini." : "Some settings could not be read.") : "Ready";
            expected.Clear();
            Revision++;
        }
    }

    public void SaveDispatched(double now)
    {
        if (saving) { saveUntil = now + 1500; }
    }

    public void SaveFenceReceived()
    {
        if (saving) { saveFence = true; }
    }

    public void Service(double now)
    {
        if (!saving || !saveFence) { return; }
        if (saveUntil.HasValue && now < saveUntil.Value) { return; }
        // EEPROM persistence is not acknowledged by firmware. Ready
        // reports only that the write request and settling time finished.
        Message = saveUntil.HasValue ? "Ready" : "Save was not dispatched.";
        saving = false;
        Revision++;
    }
}
