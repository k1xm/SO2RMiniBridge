// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;

internal sealed class ProfileWindow : Window
{
    private readonly BridgeSession session;
    // The presentation order is independent of the firmware profile IDs.
    private static readonly int[] ProfileOrder = { 2, 3, 4, 5, 6, 0, 1 };
    private readonly DropDownButton loadChoice = new() { Width = 240, Content = "Not read" };
    private readonly ComboBox transition = new() { Width = 190, ItemsSource = ProfileFields.Transitions };
    private readonly ComboBox custom = new() { Width = 130, ItemsSource = new[] { "Custom 1", "Custom 2" }, SelectedIndex = 0 };
    private readonly TextBlock startup = Ui.Text("Not read");
    private readonly TextBlock description = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock profileStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock draftStatus = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<int, Control> inputs = new();
    private readonly StackPanel[] transitionPanels = new StackPanel[4];
    private readonly TextBlock[,] speedLabels = new TextBlock[4, 3];
    private readonly StackPanel[,] speedRows = new StackPanel[4, 3];
    private readonly StackPanel editor;
    private readonly StackPanel advancedContent;
    private readonly ScrollViewer windowScroll;
    private readonly Button refresh, save, saveStartup, advanced;
    private ProfileSnapshot snapshot = ProfileSnapshot.Empty;
    private int revision = -1;
    private bool requested;
    private bool enabled;
    private DateTime requestedAt;
    private bool expanded;
    private bool loadingFields;
    private bool confirming;
    private bool editScheduled;
    private long editDue;
    private Dictionary<int, string> submittedInput;
    private bool closeWhenIdle;

    // Wait for a pause when typing numbers, but apply a completed list
    // selection on the next panel update. No EEPROM write is involved.
    private const int NumericEditDelayMs = 350;

    public ProfileWindow(BridgeSession session)
    {
        this.session = session;
        Title = "Paddle Profile";
        Width = 530;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Control Field(int id, double width)
        {
            ProfileField f = ProfileFields.All.First(x => x.Id == id);
            Control control = f.Choices == null ? IntegerBox.Create(width, f.Min < 0) :
                new ComboBox { Width = width, ItemsSource = f.Choices };
            inputs.Add(id, control);
            if (control is TextBox number)
            {
                number.TextChanged += (_, _) => InputChanged(NumericEditDelayMs);
            }
            else if (control is ComboBox choices)
            {
                choices.SelectionChanged += (_, _) => InputChanged(0);
            }
            ToolTip.SetTip(control, f.Id switch
            {
                0 => "The WinKey-style threshold reference is twice a nominal dit times this percentage. The logger may override the effective switchpoint.",
                1 => "Both released clears memory when both requests were selected and both paddles are released. Release of entry squeeze clears released-paddle memories when both paddles were held at element selection.",
                2 => "Preserve opposite-paddle memory when appropriate at element selection in Iambic A/B.",
                _ => f.Breakpoint ? "0 disables this boundary; otherwise enter a speed from 5 to 99 WPM." :
                    (((f.Id - 12) % 14) % 4) switch
                    {
                        0 => "None: no threshold-based memory; held paddles still count at selection. Held: remember a paddle held at or after the threshold. Press: remember a new press at or after the threshold. Early press / late held: remember a new press before the threshold, or a held paddle after it.",
                        1 => "Choose the duration to scale. Gap starts at key-up; the other references start at key-down.",
                        2 => "Percentage of the reference duration, 0–400.",
                        _ => "Signed time adjustment in 0.1 ms units. For instance, -80 moves the threshold 8 ms earlier."
                    }
            });
            return control;
        }

        refresh = Ui.Button("Read from Mini", () => _ = RefreshAsync());
        saveStartup = Ui.Button("Save for Power-up", SaveStartup);
        ToolTip.SetTip(refresh, "Read the Mini's current settings again. Does not load a profile or save anything for power-up.");
        ToolTip.SetTip(saveStartup, "Remember only the selected profile for power-up. Does not save temporary timing edits or other settings.");
        save = Ui.Button("Save Custom Profile", () => _ = SaveAsync());
        advanced = Ui.Button("Advanced Timing…", ToggleAdvanced);
        Button close = Ui.Button("Close", () => Close());
        StackPanel sections = new() { Spacing = 8 };
        for (int t = 0; t < 4; t++)
        {
            int b = 10 + t * 14;
            StackPanel panel = new()
            {
                Spacing = 6,
                Children =
                {
                    Ui.Row(Ui.Text("First speed boundary"), Field(b, 65), Ui.Text("Second"), Field(b + 1, 65),
                        Ui.Text("WPM (0 = disabled)")),
                    Ui.Row(Ui.Text("Speed range", width: 110), Ui.Text("Memory rule", width: 200),
                        Ui.Text("Reference", width: 195), Ui.Text("Percentage", width: 80), Ui.Text("Offset (100 µs)", width: 110))
                }
            };
            for (int r = 0; r < 3; r++)
            {
                int f = b + 2 + 4 * r;
                speedLabels[t, r] = Ui.Text("—", width: 110);
                speedRows[t, r] = Ui.Row(speedLabels[t, r], Field(f, 200), Field(f + 1, 195), Field(f + 2, 80), Field(f + 3, 110));
                panel.Children.Add(speedRows[t, r]);
            }
            transitionPanels[t] = panel;
            sections.Children.Add(panel);
            int index = t;
            ((TextBox)inputs[b]).TextChanged += (_, _) => UpdateSpeedLabels(index);
            ((TextBox)inputs[b + 1]).TextChanged += (_, _) => UpdateSpeedLabels(index);
        }
        transition.SelectionChanged += (_, _) => ShowTransition();
        transition.SelectedIndex = 0;
        editor = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Ui.Row(Ui.Text("Switchpoint (%)", width: 165), Field(0, 80)),
                Ui.Row(Ui.Text("Iambic A cancellation", width: 165), Field(1, 280)),
                Ui.Row(Ui.Text("Squeeze retention", width: 165), Field(2, 130)),
                new Border { Height = 1, Background = Brushes.LightGray },
                new TextBlock { Text = "Paddle Transition Timing", FontWeight = FontWeight.Bold },
                new TextBlock { Text = "The settings below apply to the selected transition. For example, Dah → Dit sets when the dit paddle can be remembered during a dah and its following gap. Set both speed boundaries to 0 to use one timing rule at all speeds.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                Ui.Row(Ui.Text("Sending → Remember", width: 165), transition),
                sections,
                new TextBlock { Text = "Threshold = reference × percentage / 100 + offset. Gap uses key-up as its starting point; the other references use key-down. For example, nominal dit at 50% with offset 0 opens memory halfway through a nominal dit. An offset of -80 means 8 ms earlier. Hover over a field for details.", TextWrapping = TextWrapping.Wrap, FontSize = 12 }
            }
        };
        advancedContent = new StackPanel
        {
            IsVisible = false,
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Timing changes take effect automatically.", TextWrapping = TextWrapping.Wrap },
                editor,
                Ui.Row(Ui.Text("Save timing to"), custom, save),
                new TextBlock { Text = "To retain edited timing, save it as a custom profile. Select that profile and use Save for Power-up to make it the default.", TextWrapping = TextWrapping.Wrap, FontSize = 12 }
            }
        };
        Grid bottom = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children = { advanced, close }
        };
        Grid.SetColumn(close, 1);
        StackPanel content = new()
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                Ui.Row(Ui.Text("Current profile", width: 125), loadChoice),
                description,
                profileStatus,
                Ui.Row(Ui.Text("Power-up profile", width: 125), startup),
                Ui.Row(saveStartup, refresh),
                new TextBlock { Text = "Selecting a profile takes effect immediately. Save for Power-up remembers the selected profile, but not individual timing changes.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                advancedContent,
                draftStatus,
                bottom,
                message
            }
        };
        // Grow to the natural content height. Only very small displays
        // need scrolling, and then the entire window scrolls as one unit.
        windowScroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Content = windowScroll;
        Opened += (_, _) => FitToScreen();
        Closing += (sender, e) =>
        {
            if (!session.State.Ready || session.State.Faulted || session.ShutdownRequested)
            {
                return;
            }
            // The dispatcher owns any write already submitted. If more
            // edits arrived during that write, let readback finish first.
            if (submittedInput != null && HasNewInput())
            {
                e.Cancel = true;
                closeWhenIdle = true;
                return;
            }
            // A valid edit should not be lost just because Close was
            // clicked during the short typing debounce.
            if (editScheduled && enabled && ProfileFields.Validate(snapshot.Values, out _) && ReadDraft(out var draft, out _) && DiffersFromRam(draft))
            {
                session.EditProfile(draft);
            }
        };

        // A profile choice is an action, even when it is the currently
        // selected profile. A ComboBox SelectionChanged event cannot
        // distinguish selecting the same item from dismissing the list.
        MenuFlyout profiles = new();
        foreach (int id in ProfileOrder)
        {
            MenuItem item = new() { Header = PanelSettings.Profile.Display(id) };
            item.Click += (_, _) => Dispatcher.UIThread.Post(() => { _ = SelectAsync(id); });
            profiles.Items.Add(item);
        }
        loadChoice.Flyout = profiles;
        Update(session.State);
        Request(() => session.ReadProfile());
    }

    private void ToggleAdvanced()
    {
        expanded = !expanded;
        advancedContent.IsVisible = expanded;
        advanced.Content = expanded ? "Hide Advanced Timing" : "Advanced Timing…";
        Width = expanded ? 865 : 530;
        FitToScreen();
        Update(session.State);
    }

    private void FitToScreen()
    {
        var screen = Screens?.ScreenFromPoint(Position) ?? Screens?.Primary;
        if (screen != null)
        {
            // Leave space for the native title bar and window borders.
            windowScroll.MaxHeight = Math.Max(260, screen.WorkingArea.Height / screen.Scaling - 64);
        }
    }

    private void InputChanged(int delayMs)
    {
        if (loadingFields) { return; }
        editScheduled = true;
        editDue = Environment.TickCount64 + delayMs;
    }

    private string RawInput(int id)
    {
        return inputs[id] is TextBox number ? number.Text ?? "" :
            ((ComboBox)inputs[id]).SelectedIndex.ToString(CultureInfo.InvariantCulture);
    }

    private bool HasNewInput()
    {
        return submittedInput != null && submittedInput.Any(x => RawInput(x.Key) != x.Value);
    }

    private void UpdateChoice()
    {
        loadChoice.Content = snapshot.Selected.HasValue ? PanelSettings.Profile.Display(snapshot.Selected.Value) : "Not read";
        description.Text = snapshot.Selected switch
        {
            2 => "WinKey: opposite-paddle memory opens at the switchpoint. A good starting point for most operators.",
            3 => "Accu-Keyer: remembers the opposite paddle immediately, with same-paddle repetition at the element boundary.",
            4 => "YCCC SO2R Box: immediate opposite-paddle memory; same-paddle memory depends on speed.",
            5 => "CMOS: asymmetric opposite-paddle memory, with dit memory delayed during a dah.",
            6 => "Curtis: same-paddle memory opens shortly before the element boundary.",
            0 or 1 => "Custom: timing you have saved in this slot on the Mini.",
            _ => "Select a factory or custom profile."
        };
    }

    private void UpdateSpeedLabels(int t)
    {
        int b = 10 + t * 14;
        bool firstValid = int.TryParse(((TextBox)inputs[b]).Text, out int first);
        bool secondValid = int.TryParse(((TextBox)inputs[b + 1]).Text, out int second);
        string[] labels = firstValid && secondValid ? ProfileFields.SpeedRegions(first, second) :
            new[] { "—", "—", "—" };
        for (int r = 0; r < 3; r++)
        {
            speedLabels[t, r].Text = labels[r];
            // Preserve all four stored values in an unused range. Only
            // its availability and appearance change, not the layout.
            bool unused = labels[r] == "Not used";
            speedRows[t, r].IsEnabled = !unused;
            speedRows[t, r].Opacity = unused ? 0.55 : 1.0;
            if (unused && !loadingFields)
            {
                // A half-typed invalid value must not become an invisible
                // blocker after the operator disables this range. Restore
                // only invalid input from the last confirmed values.
                for (int id = b + 2 + 4 * r; id < b + 6 + 4 * r; id++)
                {
                    ProfileField field = ProfileFields.All.First(x => x.Id == id);
                    if (inputs[id] is TextBox number && !field.TryRead(number.Text ?? "", out _) && snapshot.Values.TryGetValue(id, out int confirmed))
                    {
                        number.Text = confirmed.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }
        }
    }

    private void ShowTransition()
    {
        for (int t = 0; t < transitionPanels.Length; t++)
        {
            transitionPanels[t].IsVisible = t == transition.SelectedIndex;
        }
    }

    private void LoadFields(HashSet<int> preserve = null)
    {
        loadingFields = true;
        try
        {
            startup.Text = snapshot.Startup.HasValue ? PanelSettings.Profile.Display(snapshot.Startup.Value) : "Not read";
            UpdateChoice();
            foreach (ProfileField f in ProfileFields.All)
            {
                // Do not erase newer typing that arrived while the
                // previous live edit was waiting for readback.
                if (preserve != null && preserve.Contains(f.Id)) { continue; }
                bool known = snapshot.Values.TryGetValue(f.Id, out int value);
                if (inputs[f.Id] is TextBox number)
                {
                    string text = known ? value.ToString(CultureInfo.InvariantCulture) : "";
                    if (number.Text != text) { number.Text = text; }
                }
                else if (inputs[f.Id] is ComboBox choices)
                {
                    int index = known ? value : -1;
                    if (choices.SelectedIndex != index) { choices.SelectedIndex = index; }
                }
            }
            for (int t = 0; t < transitionPanels.Length; t++)
            {
                UpdateSpeedLabels(t);
            }
        }
        finally
        {
            loadingFields = false;
        }
    }

    public void Update(PanelState state)
    {
        // Never bind this editor to a replacement connection.
        if (!ReferenceEquals(state, session.State))
        {
            state = session.State;
        }
        snapshot = state.Profile;
        if (revision != snapshot.Revision)
        {
            revision = snapshot.Revision;
            requested = false;
            HashSet<int> preserve = submittedInput == null ? null :
                submittedInput.Where(x => RawInput(x.Key) != x.Value).Select(x => x.Key).ToHashSet();
            submittedInput = null;
            LoadFields(preserve);
            editScheduled = preserve != null && preserve.Count > 0;
            Title = snapshot.MatchesStored == false ? "Paddle Profile *" : "Paddle Profile";
            profileStatus.Text = snapshot.MatchesStored switch
            {
                false => "* Current timing differs from the saved profile.",
                null => "Saved profile comparison unavailable.",
                _ => ""
            };
            profileStatus.IsVisible = snapshot.MatchesStored != true;
            message.Text = Ui.OperatorText(snapshot.Message);
        }
        if (requested && !snapshot.Busy && DateTime.UtcNow - requestedAt > TimeSpan.FromSeconds(3))
        {
            requested = false;
            submittedInput = null;
            editScheduled = false;
            message.Text = "Profile request not started. Read from Mini to try again.";
        }
        if (snapshot.Busy)
        {
            message.Text = Ui.OperatorText(snapshot.Message);
        }
        if (!state.Running || state.Faulted)
        {
            message.Text = Ui.OperatorText(state.Message);
        }
        enabled = state.Ready && !state.Transition && !state.Recovering && !state.DeviceBusy && !state.Faulted && !requested;
        bool complete = ProfileFields.Validate(snapshot.Values, out _) && snapshot.Selected.HasValue && snapshot.Startup.HasValue;
        bool valid = ReadDraft(out var draft, out string error);
        bool dirty = complete && (!valid || DiffersFromRam(draft));
        bool liveEditable = submittedInput != null && state.Ready && !state.Transition && !state.Recovering && !state.Faulted;
        editor.IsEnabled = complete && (enabled || liveEditable) && !closeWhenIdle;
        save.IsEnabled = enabled && complete && !dirty;
        refresh.IsEnabled = enabled;
        loadChoice.IsEnabled = enabled && complete;
        saveStartup.IsEnabled = enabled && complete && !dirty && snapshot.Selected != snapshot.Startup;
        custom.IsEnabled = enabled && complete;
        advanced.IsEnabled = !snapshot.Busy && !requested;
        draftStatus.Text = dirty && !valid ? error + " Timing will not change until the input is valid." :
            dirty && !requested ? (editScheduled ? "Updating timing…" : "Timing change not sent. Edit again or Read from Mini.") : "";
        draftStatus.IsVisible = draftStatus.Text.Length != 0;

        if (closeWhenIdle && submittedInput == null)
        {
            closeWhenIdle = false;
            Dispatcher.UIThread.Post(Close);
            return;
        }
        if (enabled && complete && dirty && valid && editScheduled && !confirming && Environment.TickCount64 >= editDue)
        {
            // Preserve input during this short write/readback. Any new
            // typing remains pending and is applied after confirmation.
            editScheduled = false;
            submittedInput = inputs.Keys.ToDictionary(id => id, RawInput);
            Request(() => session.EditProfile(draft));
        }
        else if (complete && !dirty && submittedInput == null)
        {
            editScheduled = false;
        }
    }

    private bool ReadDraft(out Dictionary<int, int> draft, out string error)
    {
        draft = new Dictionary<int, int>();
        foreach (ProfileField f in ProfileFields.All)
        {
            int value;
            bool valid;
            if (inputs[f.Id] is TextBox number)
            {
                valid = f.TryRead(number.Text ?? "", out value);
            }
            else
            {
                value = ((ComboBox)inputs[f.Id]).SelectedIndex;
                valid = f.Valid(value);
            }
            if (!valid)
            {
                string section = f.Id < 10 ? "" : ProfileFields.Transitions[(f.Id - 10) / 14] + ": ";
                error = section + f.Label + " must be " + (f.Breakpoint ? "0 or 5–99" : $"{f.Min}–{f.Max}") + ".";
                return false;
            }
            draft.Add(f.Id, value);
        }
        return ProfileFields.Validate(draft, out error);
    }

    private bool DiffersFromRam(IReadOnlyDictionary<int, int> draft) =>
        draft.Any(x => !snapshot.Values.TryGetValue(x.Key, out int current) || current != x.Value);

    private bool Dirty() => !ReadDraft(out var draft, out _) || DiffersFromRam(draft);

    private async Task<bool> ConfirmAsync(string title, string text, string affirmative)
    {
        confirming = true;
        try
        {
            return await Ui.Confirm(this, title, text, affirmative);
        }
        finally
        {
            confirming = false;
        }
    }

    private void Request(Action action)
    {
        requested = true;
        requestedAt = DateTime.UtcNow;
        action();
        Update(session.State);
        if (!snapshot.Busy && requested) { message.Text = "Waiting for Mini…"; }
    }

    private async Task SelectAsync(int id)
    {
        if (!enabled || !snapshot.Selected.HasValue) { return; }
        bool same = id == snapshot.Selected.Value;
        bool draftDirty = Dirty();
        bool ramMayDiffer = snapshot.MatchesStored != true;
        if (same && !draftDirty && !ramMayDiffer) { return; }

        // Applied but temporary timing edits are just as important as
        // unapplied field edits. Cancel leaves both RAM and UI unchanged.
        if (draftDirty || ramMayDiffer)
        {
            string changes = draftDirty && ramMayDiffer ? "Unapplied edits and any modified current timing" :
                draftDirty ? "Unapplied edits" : "Any modified current timing";
            string name = PanelSettings.Profile.Display(id);
            if (!await ConfirmAsync(same ? "Reload profile" : "Change profile",
                changes + " will be discarded. Load " + name + "?", same ? "Reload" : "Change"))
            {
                return;
            }
        }
        if (enabled)
        {
            Request(() => session.ReadProfile(id));
        }
    }

    private void SaveStartup()
    {
        if (!enabled || !snapshot.Selected.HasValue || snapshot.Selected == snapshot.Startup || Dirty()) { return; }
        Request(() => session.SaveStartupProfile());
    }

    private async Task RefreshAsync()
    {
        if (!enabled) { return; }
        if (Dirty() && !await ConfirmAsync("Read from Mini", "Discard unapplied edits and read the current settings again?", "Read")) { return; }
        Request(() => session.ReadProfile());
    }

    private async Task SaveAsync()
    {
        if (!enabled || custom.SelectedIndex < 0) { return; }
        if (Dirty())
        {
            message.Text = "Wait for valid timing changes to be confirmed before saving.";
            return;
        }
        int slot = custom.SelectedIndex;
        if (await ConfirmAsync("Save custom profile", "Overwrite Custom " + (slot + 1) + " with the current timing? The selected profile will not change.", "Save"))
        {
            Request(() => session.SaveProfile(slot));
        }
    }
}
