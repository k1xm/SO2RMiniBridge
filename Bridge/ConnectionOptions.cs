// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;
using System.Linq;
using System.Collections.Generic;

internal enum TransportMode { Manual, Serial, Tcp, Pipes }
internal static class TransportLabels
{
    public static string DisplayName(this TransportMode mode) => mode == TransportMode.Tcp ? "TCP" : mode.ToString();
}
internal sealed record ConnectionOptions(string Mini, TransportMode Mode, string OtrspPort, string WinkeyPort)
{
    public const int DefaultOtrspTcpPort = 17701;
    public const int DefaultWinkeyTcpPort = 17702;
    public int OtrspTcpPort { get; init; } = DefaultOtrspTcpPort;
    public int WinkeyTcpPort { get; init; } = DefaultWinkeyTcpPort;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentException("Select a supported logger transport.");
        }
        if (string.IsNullOrWhiteSpace(Mini))
        {
            throw new ArgumentException("Select the Mini COM port.");
        }
        if (Mode == TransportMode.Pipes && !OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows message-mode pipes are not available on this OS.");
        }
        if (Mode == TransportMode.Tcp && (OtrspTcpPort is < 1 or > 65535 ||
            WinkeyTcpPort is < 1 or > 65535 || OtrspTcpPort == WinkeyTcpPort))
        {
            throw new ArgumentException("Enter two distinct TCP ports from 1 to 65535.");
        }
        if (Mode == TransportMode.Serial && (string.IsNullOrWhiteSpace(OtrspPort) || string.IsNullOrWhiteSpace(WinkeyPort) ||
            new[] { Mini, OtrspPort, WinkeyPort }.Distinct(StringComparer.OrdinalIgnoreCase).Count() != 3))
        {
            throw new ArgumentException("Select three distinct COM ports (the Mini and bridge ends of the two virtual pairs).");
        }
    }
    public void ValidateAvailablePorts(IEnumerable<string> ports)
    {
        Validate();
        HashSet<string> available = new(ports, StringComparer.OrdinalIgnoreCase);
        foreach (string port in Mode == TransportMode.Serial ? new[] { Mini, OtrspPort, WinkeyPort } : new[] { Mini })
        {
            if (!available.Contains(port))
            {
                throw new ArgumentException("Saved port " + port + " is not available.");
            }
        }
    }
}

