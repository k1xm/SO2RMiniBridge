// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
// Tracks the dev6–dev8 parser framing only; all command execution and CW timing
// remain in the Mini. Feed only bytes successfully submitted to the UART.
// This is intentionally version-specific: check it against KeyerProtocol.cpp
// before qualifying any other firmware version.
internal sealed class WinkeyBoundary
{
    private static readonly byte[] lengths = { 1,1,1,1,2,3,1,0,0,1,0,1,1,1,1,15,1,1,1,0,1,0,1,1,1,1,1,0,1,1,0,0 };
    private int remaining;
    private int count;
    private int discard;
    private byte command;

    public bool AtBoundary => remaining == 0 && discard == 0;

    public void Feed(byte value)
    {
        if (discard != 0)
        {
            discard--;
            return;
        }
        if (remaining == 0)
        {
            if (value < 32)
            {
                command = value;
                remaining = lengths[value];
                count = 0;
            }
            return;
        }

        remaining--;
        count++;
        if (count == 1)
        {
            if ((command == 0 && (value == 0 || value == 4 || value == 14 || value == 15)) ||
                (command == 22 && value >= 1 && value <= 3))
            {
                remaining = 1;
            }
            else if (command == 0 && value == 13)
            {
                discard = 256;
            }
        }
    }
}
