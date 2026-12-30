// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
// See LICENSE for terms.
using System;
using System.Text;

// A Mini response is under 40 bytes including CR. A discarded line is a
// connection fault, not something that may silently shift query ownership.
internal sealed class LineFramer
{
    private readonly StringBuilder line = new StringBuilder();
    private readonly Action<string> complete;
    private readonly Action<string> fault;
    private bool discard;

    public LineFramer(Action<string> complete, Action<string> fault)
    {
        this.complete = complete;
        this.fault = fault;
    }

    public void Feed(byte value)
    {
        if (discard)
        {
            return;
        }
        if (value == 13)
        {
            if (line.Length != 0)
            {
                string result = line.ToString();
                line.Clear();
                complete(result);
            }
            return;
        }
        if (value < 32 || value > 126 || line.Length >= 38)
        {
            discard = true;
            fault("Invalid or overlength Mini response.");
            return;
        }
        line.Append((char)value);
    }
}
