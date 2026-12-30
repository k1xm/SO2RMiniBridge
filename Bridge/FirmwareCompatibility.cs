// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Globalization;
using System.Text.RegularExpressions;

internal static class FirmwareCompatibility
{
    public const uint CAP_SPEED_POT = 0x00000001U;
    public static bool SupportsApi(string line) => line == "VAPI1";

    public static bool TryCapabilities(string line, out uint capabilities)
    {
        capabilities = 0;
        return line != null && Regex.IsMatch(line, @"\AVCAP[0-9A-F]{8}\z") &&
            uint.TryParse(line.AsSpan(4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out capabilities);
    }

    public static string Requirement => "Bridge requires VAPI1, VCAP and KT support.";
}
