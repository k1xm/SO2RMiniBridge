// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

// Configuration snapshot, not a raw EEPROM image. General fields describe
// current RAM, while VPSTART and the two custom tables are saved records.
// Import restores the general/active fields only to RAM and the saved
// selection and custom tables to EEPROM. Do not use VSAVE for import.
// VINITRX uses indices 0..3 for RX1, RX2, RX1S, RX2S.
internal sealed record ConfigurationBackup(int FormatVersion, string Firmware, Dictionary<string, int> Fields)
{
    public const int CurrentFormat = 1;
    public const string SupportedFirmware = "0.9-dev19";
    
    public const int MaxFileBytes = 64 * 1024;

    private static readonly string[] StartupRx = { "1", "2", "1S", "2S" };
    public static readonly string[] General = PanelSettings.All.Select(s => s.Name)
        .Concat(new[] { "VINITTX", "VINITRX", "VPSTART" }).ToArray();
    public static readonly string[] Names = General.Concat(TableNames(null)).Concat(TableNames(0)).Concat(TableNames(1)).ToArray();
    private static readonly Dictionary<string, (int Min, int Max)> GeneralBounds = PanelSettings.All
        .ToDictionary(s => s.Name, s => (s.Min, s.Max));

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static string[] TableNames(int? slot)
    {
        return ProfileFields.All.Select(f => slot.HasValue ? "VMP" + slot.Value.ToString("D2", CultureInfo.InvariantCulture) +
            f.Id.ToString("D2", CultureInfo.InvariantCulture) : f.Name).ToArray();
    }

    public static Dictionary<int, int> Table(IReadOnlyDictionary<string, int> fields, int? slot)
    {
        string[] names = TableNames(slot);
        Dictionary<int, int> table = new();
        for (int i = 0; i < names.Length; i++)
        {
            if (fields.TryGetValue(names[i], out int value)) { table[ProfileFields.All[i].Id] = value; }
        }
        return table;
    }

    private static bool ValidValue(string name, int value)
    {
        if (GeneralBounds.TryGetValue(name, out var bounds)) { return value >= bounds.Min && value <= bounds.Max; }
        if (name == "VINITTX") { return value is 1 or 2; }
        if (name == "VINITRX") { return value >= 0 && value < StartupRx.Length; }
        if (name == "VPSTART") { return value >= 0 && value <= 6; }
        if (!Names.Contains(name, StringComparer.Ordinal)) { return false; }
        if (name.StartsWith("VMP", StringComparison.Ordinal) &&
            int.TryParse(name.AsSpan(name.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
        {
            return Array.Find(ProfileFields.All, f => f.Id == id)?.Valid(value) == true;
        }
        return false;
    }

    public static bool TryRead(string name, string line, out int value)
    {
        value = 0;
        if (!line.StartsWith(name, StringComparison.Ordinal)) { return false; }
        string suffix = line.Substring(name.Length);
        if (name == "VINITRX")
        {
            value = Array.IndexOf(StartupRx, suffix);
            return value >= 0;
        }
        return int.TryParse(suffix, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) &&
            ValidValue(name, value);
    }

    public static string Write(string name, int value)
    {
        if (!ValidValue(name, value)) { throw new ArgumentException("Invalid configuration field " + name); }
        return name == "VINITRX" ? name + StartupRx[value] : name + value.ToString(CultureInfo.InvariantCulture);
    }

    public bool Validate(out string error)
    {
        if (FormatVersion != CurrentFormat || string.IsNullOrWhiteSpace(Firmware) || Fields == null || Fields.Count != Names.Length)
        {
            error = "Unsupported firmware or backup format, or incomplete file.";
            return false;
        }
        foreach (string name in Names)
        {
            if (!Fields.TryGetValue(name, out int value) || !ValidValue(name, value))
            {
                error = "Missing or invalid setting: " + name;
                return false;
            }
        }
        foreach (int? slot in new int?[] { null, 0, 1 })
        {
            if (!ProfileFields.Validate(Table(Fields, slot), out error)) { return false; }
        }
        error = "";
        return true;
    }

    public static ConfigurationBackup FromFields(IReadOnlyDictionary<string, int> fields, string firmware = SupportedFirmware)
    {
        // Use the same order as the explicit queries.
        return new(CurrentFormat, firmware, Names.Where(fields.ContainsKey).ToDictionary(name => name, name => fields[name]));
    }

    public string ToJson()
    {
        if (!Validate(out string error)) { throw new InvalidDataException(error); }
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    public static ConfigurationBackup Parse(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxFileBytes) { throw new InvalidDataException("Configuration file is too large."); }
        // Reject duplicate names rather than silently using the last value.
        using JsonDocument document = JsonDocument.Parse(json);
        CheckObject(document.RootElement);
        ConfigurationBackup backup = JsonSerializer.Deserialize<ConfigurationBackup>(json, JsonOptions);
        if (backup == null) { throw new InvalidDataException("Empty configuration."); }
        if (!backup.Validate(out string error)) { throw new InvalidDataException(error); }
        return backup;

        static void CheckObject(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) { return; }
            HashSet<string> names = new(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) { throw new InvalidDataException("Duplicate field: " + property.Name); }
                CheckObject(property.Value);
            }
        }
    }

    // Only allow commands generated by the dedicated transfer operation.
    // No external strings, native KT, or general OTRSP injection.
    public static bool IsTransferCommand(string command)
    {
        if (string.IsNullOrEmpty(command)) { return false; }
        if (command[0] == '?') { return Names.Contains(command.Substring(1), StringComparer.Ordinal); }
        // VSAVE is deliberately not admitted: the file has no saved
        // general values. VPSAVE preserves them on dev9.
        if (command == "VPSAVE" || command == "VMSAVE0" || command == "VMSAVE1") { return true; }
        if (RadioMapping.IsWrite(command) || PanelSettings.IsWrite(command)) { return true; }
        if (ProfileFields.IsWrite(command)) { return true; }
        foreach (string name in new[] { "VINITTX", "VINITRX" })
        {
            if (TryRead(name, command, out int value) && Write(name, value) == command) { return true; }
        }
        return false;
    }
}
