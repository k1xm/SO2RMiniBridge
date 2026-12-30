// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System;

// A syntax check for an editable integer field, not a range check.
// Empty text and a lone minus are intermediate states, never wire values.
internal static class IntegerText
{
    public static bool Accepts(string text, bool signed)
    {
        if (string.IsNullOrEmpty(text)) { return true; }
        int first = signed && text[0] == '-' ? 1 : 0;
        for (int i = first; i < text.Length; i++)
        {
            if (text[i] < '0' || text[i] > '9') { return false; }
        }
        return true;
    }

    public static bool AcceptsInsertion(string text, int selectionStart, int selectionEnd, string insertion, bool signed)
    {
        text ??= "";
        insertion ??= "";
        int start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        int end = Math.Clamp(Math.Max(selectionStart, selectionEnd), start, text.Length);
        return Accepts(text.Substring(0, start) + insertion + text.Substring(end), signed);
    }
}
