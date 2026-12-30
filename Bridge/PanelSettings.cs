// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

internal sealed record DeviceSetting(string Name, string Label, int Min, int Max, string[] Choices = null)
{
    // Firmware accepts two encodings for dah priority (1 and 3).
    // Keep both valid on the wire but display just one operator choice.
    public int ChoiceIndex(int value)
    {
        if (Name == "VUPRI" && value == 3)
        {
            value = 1;
        }
        int index = value - Min;
        return Choices != null && index >= 0 && index < Choices.Length ? index : -1;
    }

    public bool TryChoiceValue(int index, out int value)
    {
        value = Min + index;
        return Choices != null && index >= 0 && index < Choices.Length && value <= Max;
    }

    public string Display(int value)
    {
        int index = ChoiceIndex(value);
        return index < 0 ? value.ToString(CultureInfo.InvariantCulture) : Choices[index];
    }

    public bool TryRead(string message, out int value)
    {
        value = 0;
        return message.StartsWith(Name, StringComparison.Ordinal) &&
            int.TryParse(message.AsSpan(Name.Length), NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
            value >= Min && value <= Max;
    }
}

internal static class PanelSettings
{
    // Bounds from the Mini operator configuration. MAP entries are read
    // here, but their writes go through the dedicated maintenance path.
    // Profile-specific commands are validated separately by ProfileFields.
    public static readonly DeviceSetting[] All =
    {
        new("VSPEED", "Preset speed (WPM)", 5, 99),
        new("VMODE", "Keyer mode", 0, 3, new[] { "Iambic B", "Iambic A", "Ultimatic", "Bug" }),
        new("VREVERSE", "Paddle reversal", 0, 1, new[] { "Normal", "Reverse" }),
        new("VWEIGHT", "Weight", 10, 90),
        new("VRATIO", "Dit/dah ratio setting", 33, 66),
        new("VCOMP", "Keying compensation (ms)", 0, 255),
        new("VEXT", "First-element extension (ms)", 0, 255),
        new("VPTT", "Keyer PTT", 0, 1, new[] { "Off", "On" }),
        new("VLEAD", "PTT lead (10 ms units)", 0, 255),
        new("VTAIL", "PTT tail (10 ms units)", 0, 255),
        new("VHANG", "PTT hang setting", 0, 3),
        new("VMINSPD", "Operator speed minimum (WPM)", 5, 99),
        new("VSPDRNG", "Operator speed range (WPM)", 0, 94),
        new("VUPRI", "Ultimatic priority", 0, 3, new[] { "Last paddle pressed", "Dah priority", "Dit priority" }),
        new("VPROFILE", "Paddle profile", 0, 6, new[] { "Custom 1", "Custom 2", "WinKey", "Accu-Keyer", "YCCC SO2R Box", "CMOS", "Curtis" }),
        new("VWKCFG", "Logger timing control", 0, 1, new[] { "Operator", "Logger may override" }),
        new("VLATCH", "Automatic RX latch", 0, 1, new[] { "Off", "On" }),
        new("VBREAK", "Paddle break-in retention", 0, 1, new[] { "Off", "On" }),
        new("MAP1", "Logical radio 1", 1, 2),
        new("MAP2", "Logical radio 2", 1, 2),
        new("VECHO", "Character echo", 0, 1, new[] { "Late (recommended)", "Early" })
    };

    public static DeviceSetting Mode => All[1];
    public static DeviceSetting Priority => Array.Find(All, x => x.Name == "VUPRI");
    public static DeviceSetting Profile => Array.Find(All, x => x.Name == "VPROFILE");
    public static readonly DeviceSetting Mapping = new("MAP", "Radio mapping", 0, 3, new[]
        { "Normal (1–1, 2–2)", "Swapped (1–2, 2–1)", "Both to radio 1", "Both to radio 2" });
    // The editor represents the two wire fields as one pair of limits.
    // All and exported configurations still use the original minimum/span.
    public static DeviceSetting SpeedMinimum => Array.Find(All, s => s.Name == "VMINSPD");
    public static DeviceSetting SpeedSpan => Array.Find(All, s => s.Name == "VSPDRNG");
    public static readonly DeviceSetting SpeedLimits = new("SPEEDLIMITS", "Operator speed limits (WPM)", 5, 99);
    public static readonly DeviceSetting[] Visible = All.Where(s => s.Name != "VUPRI" && s.Name != "VPROFILE" &&
        s.Name != "VMINSPD" && s.Name != "VSPDRNG" && !s.Name.StartsWith("MAP", StringComparison.Ordinal))
        .Append(Mapping).Append(SpeedLimits).OrderBy(s => s.Label, StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool TrySpeedLimits(IReadOnlyDictionary<string, int> values, out int minimum, out int maximum)
    {
        maximum = 0;
        if (!values.TryGetValue("VMINSPD", out minimum) || minimum < 5 || minimum > 99 ||
            !values.TryGetValue("VSPDRNG", out int span) || span < 0 || span > 94)
        {
            return false;
        }
        maximum = Math.Min(99, minimum + span);
        return true;
    }

    public static (DeviceSetting Setting, int Value)[] SpeedLimitChanges(IReadOnlyDictionary<string, int> values, int minimum, int maximum)
    {
        if (!TrySpeedLimits(values, out int oldMinimum, out _) || minimum < 5 || maximum > 99 || minimum > maximum)
        {
            return Array.Empty<(DeviceSetting, int)>();
        }
        // Expand a decreasing minimum's upper boundary first when possible.
        // This avoids unnecessary transient speed clamping during the two writes.
        var minChange = (SpeedMinimum, minimum);
        var spanChange = (SpeedSpan, maximum - minimum);
        return minimum < oldMinimum ? new[] { spanChange, minChange } : new[] { minChange, spanChange };
    }
    public static readonly string[] KeyerModes = { "Iambic A", "Iambic B", "Ultimatic", "Dit Priority", "Dah Priority", "Bug" };

    public static int KeyerModeIndex(IReadOnlyDictionary<string, int> values)
    {
        if (!values.TryGetValue("VMODE", out int mode)) { return -1; }
        if (mode == 2)
        {
            if (!values.TryGetValue("VUPRI", out int priority)) { return -1; }
            return priority switch { 0 => 2, 2 => 3, 1 or 3 => 4, _ => -1 };
        }
        return mode switch { 1 => 0, 0 => 1, 3 => 5, _ => -1 };
    }

    public static (DeviceSetting Setting, int Value)[] KeyerModeChanges(int index)
    {
        return index switch
        {
            0 => new[] { (Mode, 1) },
            1 => new[] { (Mode, 0) },
            2 => new[] { (Priority, 0), (Mode, 2) },
            3 => new[] { (Priority, 2), (Mode, 2) },
            4 => new[] { (Priority, 1), (Mode, 2) },
            5 => new[] { (Mode, 3) },
            _ => Array.Empty<(DeviceSetting, int)>()
        };
    }

    public static bool IsWrite(string command)
    {
        foreach (DeviceSetting setting in All)
        {
            if (!setting.Name.StartsWith("MAP", StringComparison.Ordinal) && setting.TryRead(command, out _))
            {
                return true;
            }
        }
        return false;
    }
}
