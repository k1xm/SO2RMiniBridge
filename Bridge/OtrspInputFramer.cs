// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.Text;

// OTRSP input is a CR-delimited stream, not a TCP packet or pipe message.
// Ignore an invalid command through its CR; never forward a truncated prefix.
internal sealed class OtrspInputFramer
{
    private readonly StringBuilder buffer = new StringBuilder(15);
    private readonly Action<string> command;
    private bool discard;

    public OtrspInputFramer(Action<string> command)
    {
        this.command = command;
    }

    public void Feed(byte[] bytes)
    {
        foreach (byte value in bytes)
        {
            if (value == 13)
            {
                if (!discard && buffer.Length != 0)
                {
                    command(buffer.ToString());
                }
                buffer.Clear();
                discard = false;
            }
            else if (value == 10 && buffer.Length == 0 && !discard)
            {
                // Accept CRLF clients while retaining CR as the delimiter.
            }
            else if (value < 32 || value > 126 || buffer.Length >= 15)
            {
                discard = true;
            }
            else if (!discard)
            {
                buffer.Append((char)value);
            }
        }
    }
}
