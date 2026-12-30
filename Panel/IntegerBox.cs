// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

// Keep the standard TextBox appearance and editing behavior. Filter
// typed text before the TextBox changes its selection or contents.
internal static class IntegerBox
{
    public static TextBox Create(double width, bool signed = false)
    {
        TextBox box = new() { Width = width };
        string accepted = "";
        box.AddHandler(InputElement.TextInputEvent, (sender, e) =>
        {
            if (!IntegerText.AcceptsInsertion(box.Text, box.SelectionStart, box.SelectionEnd, e.Text, signed))
            {
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);

        // Record legal values synchronously, including programmatic
        // readback, before any later paste or editing event.
        box.TextChanging += (sender, e) =>
        {
            string value = box.Text ?? "";
            if (IntegerText.Accepts(value, signed)) { accepted = value; }
        };

        // Paste and other non-typing edits can bypass TextInput.
        // Reject an invalid result as a whole, rather than changing
        // the meaning of pasted text by stripping characters from it.
        box.TextChanged += (sender, e) =>
        {
            string value = box.Text ?? "";
            if (IntegerText.Accepts(value, signed))
            {
                accepted = value;
            }
            else
            {
                int caret = Math.Min(box.CaretIndex, accepted.Length);
                box.Text = accepted;
                box.CaretIndex = caret;
                box.SelectionStart = caret;
                box.SelectionEnd = caret;
            }
        };
        return box;
    }
}
