// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

internal sealed class DeviceWindow : Window
{
    private readonly Func<BridgeSession> getSession;
    private readonly ComboBox settingSelector = new() { Width = 255 };
    private readonly TextBlock confirmed = Ui.Text("—");
    private readonly TextBlock range = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TextBlock currentProfile = Ui.Text("Not read");
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox number = IntegerBox.Create(120);
    private readonly TextBox maximumSpeed = IntegerBox.Create(90);
    private readonly TextBlock speedTo = Ui.Text("to");
    private readonly TextBlock speedWpm = Ui.Text("WPM");
    private readonly ComboBox choices = new() { Width = 255 };
    private readonly Button apply, refresh, save, profiles, factoryReset, export, import;
    private bool transferring;
    private PanelState state = PanelState.Empty();
    private string lastStatus = "";
    private BridgeSession lastSession;
    private int lastRevision;
    private ProfileWindow profileWindow;

    public DeviceWindow(Func<BridgeSession> getSession)
    {
        this.getSession = getSession;
        Title = "Mini Settings";
        Width = 470;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        settingSelector.ItemsSource = PanelSettings.Visible.Select(x => x.Label).ToArray();
        apply = Ui.Button("Apply", Apply);
        refresh = Ui.Button("Read from Mini", Refresh);
        save = Ui.Button("Save for Power-up", Save);
        profiles = Ui.Button("Paddle Profile…", () => _ = ShowProfilesAsync());
        factoryReset = Ui.Button("Factory reset…", () => _ = ResetFactoryAsync());
        export = Ui.Button("Export configuration…", () => _ = TransferAsync(false));
        import = Ui.Button("Import configuration…", () => _ = TransferAsync(true));
        Button close = Ui.Button("Close", () => Close());
        settingSelector.SelectionChanged += (_, _) => SelectField();
        ToolTip.SetTip(apply, "Apply the selected setting now. It will not be saved for power-up until you save it.");
        ToolTip.SetTip(refresh, "Read the current settings again. Unapplied input is discarded; changes already applied remain in the Mini.");
        ToolTip.SetTip(save, "Save all applied general settings and the selected paddle profile for power-up, not temporary timing edits.");
        ToolTip.SetTip(close, "Close the window. Applied changes remain in the Mini; unapplied input is discarded.");
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 9,
            Children =
            {
                Ui.Row(Ui.Text("Setting", width: 100), settingSelector),
                Ui.Row(Ui.Text("Current value", width: 100), confirmed),
                Ui.Row(Ui.Text("New value", width: 100), number, speedTo, maximumSpeed, speedWpm, choices),
                range,
                Ui.Row(apply, refresh, save),
                new TextBlock { Text = "Apply changes the selected setting immediately. Save for Power-up retains all applied general settings and the selected paddle profile when the Mini is restarted.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                new Border { Height = 1, Background = Brushes.LightGray },
                Ui.Row(profiles, currentProfile),
                new TextBlock { Text = "Custom paddle timing edits are saved separately.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                new Border { Height = 1, Background = Brushes.LightGray },
                Ui.Row(export, import),
                new TextBlock { Text = "Mapping, configuration transfer and factory reset require a Manual connection.", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                new DockPanel
                {
                    Children = { factoryReset, close }
                },
                message
            }
        };
        profiles.HorizontalAlignment = HorizontalAlignment.Left;
        DockPanel.SetDock(factoryReset, Dock.Left);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        lastSession = getSession();
        state = lastSession?.State ?? PanelState.Empty();
        lastRevision = state.DeviceRevision;
        settingSelector.SelectedIndex = Array.FindIndex(PanelSettings.Visible, x => x.Name == "VECHO");
        Update(state);
    }

    private DeviceSetting Setting => PanelSettings.Visible[Math.Max(0, settingSelector.SelectedIndex)];
    private bool IsMode => Setting.Name == "VMODE";
    private bool IsMapping => Setting.Name == "MAP";
    private bool IsSpeedLimits => Setting == PanelSettings.SpeedLimits;

    private bool ConfirmedValue(out int value)
    {
        if (IsMode)
        {
            value = PanelSettings.KeyerModeIndex(state.Settings);
            return value >= 0;
        }
        if (IsMapping)
        {
            value = RadioMapping.Index(state.Settings);
            return value >= 0;
        }
        if (IsSpeedLimits)
        {
            return PanelSettings.TrySpeedLimits(state.Settings, out value, out _);
        }
        return state.Settings.TryGetValue(Setting.Name, out value);
    }

    private void SelectField()
    {
        LoadEditor();
        lastStatus = "";
        Update(state);
    }

    private void LoadEditor()
    {
        DeviceSetting s = Setting;
        bool enumerated = s.Choices != null;
        number.IsVisible = !enumerated;
        number.Width = IsSpeedLimits ? 90 : 120;
        speedTo.IsVisible = maximumSpeed.IsVisible = speedWpm.IsVisible = IsSpeedLimits;
        choices.IsVisible = enumerated;
        choices.ItemsSource = IsMode ? PanelSettings.KeyerModes : s.Choices;
        bool known = ConfirmedValue(out int value);
        number.Text = known ? value.ToString() : "";
        maximumSpeed.Text = IsSpeedLimits && PanelSettings.TrySpeedLimits(state.Settings, out _, out int max) ? max.ToString() : "";
        choices.SelectedIndex = known && enumerated ? (IsMode ? value : s.ChoiceIndex(value)) : -1;
    }

    public void Update(PanelState snapshot)
    {
        state = snapshot;
        BridgeSession current = getSession();
        if (current != lastSession || state.DeviceRevision != lastRevision)
        {
            lastSession = current;
            lastRevision = state.DeviceRevision;
            LoadEditor();
        }
        DeviceSetting s = Setting;
        bool known = ConfirmedValue(out int value);
        confirmed.Text = !known ? "Not read / unsupported" : IsMode ? PanelSettings.KeyerModes[value] : s.Display(value);
        range.Text = s.Choices == null ? $"Allowed: {s.Min}–{s.Max}" : "";
        bool enabled = state.Ready && !state.Transition && !state.Recovering && !state.DeviceBusy && !state.Faulted && !transferring;
        settingSelector.IsEnabled = number.IsEnabled = maximumSpeed.IsEnabled = choices.IsEnabled = enabled;
        apply.IsEnabled = enabled && known && (s.Name != "VSPEED" || state.SpeedManual) && (!IsMapping || state.MaintenanceAllowed);
        factoryReset.IsEnabled = enabled && state.MaintenanceAllowed;
        export.IsEnabled = import.IsEnabled = enabled && state.MaintenanceAllowed;
        ToolTip.SetTip(export, state.MaintenanceAllowed ? "Read and export the Mini configuration, including current and saved paddle profiles." : "Configuration export requires a Manual connection and supported firmware.");
        ToolTip.SetTip(import, state.MaintenanceAllowed ? "Restore current settings and saved paddle profiles. Other settings saved for power-up are not changed." : "Configuration import requires a Manual connection and supported firmware.");
        if (IsMapping)
        {
            range.Text = state.MaintenanceAllowed ? "Map logical radios to physical radios." : "Changing the map requires compatible firmware and a Manual connection.";
        }
        ToolTip.SetTip(factoryReset, state.MaintenanceAllowed ? "Restore all Mini settings and custom profiles to factory defaults." :
            "Factory reset requires compatible firmware and a Manual connection.");
        refresh.IsEnabled = save.IsEnabled = enabled;
        profiles.IsEnabled = enabled;
        currentProfile.Text = state.Settings.TryGetValue("VPROFILE", out int profile)
            ? PanelSettings.Profile.Display(profile) : "Not read";
        if (!state.Ready)
        {
            currentProfile.Text = "Requires compatible firmware";
        }
        if (s.Name == "VSPEED" && state.Ready && !state.SpeedManual)
        {
            range.Text = "Speed is controlled by the pot or logger.";
        }
        if (IsSpeedLimits)
        {
            if (PanelSettings.TrySpeedLimits(state.Settings, out int min, out int max))
            {
                confirmed.Text = $"{min}–{max} WPM";
            }
            range.Text = "Minimum and maximum, from 5 to 99 WPM.";
            if (state.Ready)
            {
                range.Text += " The logger uses its own range while its keyer connection is open.";
            }
        }
        range.IsVisible = !string.IsNullOrEmpty(range.Text);
        string status = Ui.OperatorText(state.DeviceMessage);
        if (lastStatus != status)
        {
            message.Text = status;
            lastStatus = status;
        }
        profileWindow?.Update(snapshot);
    }

    private bool TryInput(out int value)
    {
        if (IsMode)
        {
            value = choices.SelectedIndex;
            return value >= 0 && value < PanelSettings.KeyerModes.Length;
        }
        DeviceSetting setting = Setting;
        if (setting.Choices != null)
        {
            return setting.TryChoiceValue(choices.SelectedIndex, out value);
        }
        return int.TryParse(number.Text, out value) && value >= setting.Min && value <= setting.Max;
    }

    private bool TrySpeedInput(out int minimum, out int maximum)
    {
        maximum = 0;
        return int.TryParse(number.Text, out minimum) && int.TryParse(maximumSpeed.Text, out maximum) &&
            minimum >= 5 && minimum <= maximum && maximum <= 99;
    }

    private bool HasUnappliedInput()
    {
        if (IsSpeedLimits)
        {
            return PanelSettings.TrySpeedLimits(state.Settings, out int currentMin, out int currentMax) &&
                (!TrySpeedInput(out int min, out int max) || min != currentMin || max != currentMax);
        }
        return ConfirmedValue(out int current) && (!TryInput(out int input) || input != current);
    }

    private void Apply()
    {
        DeviceSetting setting = Setting;
        bool isMode = IsMode;
        bool isMapping = IsMapping;
        if (IsSpeedLimits)
        {
            if (!TrySpeedInput(out int minimum, out int maximum))
            {
                message.Text = "Enter minimum and maximum from 5 to 99 WPM, with minimum no greater than maximum.";
                return;
            }
            lastStatus = "";
            getSession()?.ApplySpeedLimits(minimum, maximum);
            return;
        }
        if (!TryInput(out int value))
        {
            message.Text = IsMode || setting.Choices != null ? "Select a value." : $"Enter an integer between {setting.Min} and {setting.Max}.";
            return;
        }
        lastStatus = "";
        BridgeSession session = getSession();
        if (session == getSession() && session != null)
        {
            if (isMode) { session.ApplyMode(value); }
            else if (isMapping) { session.ApplyMapping(value); }
            else { session.Apply(setting, value); }
        }
    }

    private void Refresh()
    {
        lastStatus = "";
        BridgeSession session = getSession();
        if (session == getSession()) { session?.Refresh(); }
    }

    private void Save()
    {
        if (HasUnappliedInput())
        {
            message.Text = "Apply your new value before saving, or use Read from Mini to discard it.";
            return;
        }
        lastStatus = "";
        getSession()?.Save();
    }

    private async Task TransferAsync(bool restoring)
    {
        BridgeSession session = getSession();
        if (transferring || session == null || !state.MaintenanceAllowed) { return; }
        transferring = true;
        Update(state);
        string result = null;
        try
        {
            var fileType = new FilePickerFileType("Mini configuration files") { Patterns = new[] { "*.json" } };
            if (restoring)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Import Mini configuration", AllowMultiple = false, FileTypeFilter = new[] { fileType }
                });
                using IStorageFile file = files.FirstOrDefault();
                if (file == null) { return; }
                string path = file.TryGetLocalPath();
                if (string.IsNullOrEmpty(path)) { throw new IOException("Select a local file."); }
                ConfigurationBackup backup = await Task.Run(() =>
                {
                    using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length > ConfigurationBackup.MaxFileBytes) { throw new InvalidDataException("Configuration file is too large."); }
                    using StreamReader reader = new(stream);
                    return ConfigurationBackup.Parse(reader.ReadToEnd());
                });
                if (!await Ui.Confirm(this, "Import configuration",
                    "Restore the current general settings, radio mapping and paddle timing without saving them for power-up? Saved custom profiles and the power-up profile selection will also be restored. Other settings saved for power-up will not change. Export the current configuration first if you want to keep it. A failed import may leave partial changes.", "Restore"))
                {
                    return;
                }
                if (session != getSession()) { throw new InvalidOperationException("Mini connection changed."); }
                await session.TransferConfigurationAsync(backup);
                result = "Configuration restored and checked.";
            }
            else
            {
                using IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Export Mini configuration",
                    SuggestedFileName = $"SO2RMini-{DateTime.Now:yyyyMMdd-HHmmss}.json",
                    DefaultExtension = "json", ShowOverwritePrompt = true, FileTypeChoices = new[] { fileType }
                });
                if (file == null) { return; }
                string path = file.TryGetLocalPath();
                if (string.IsNullOrEmpty(path)) { throw new IOException("Select a local file."); }
                if (session != getSession()) { throw new InvalidOperationException("Mini connection changed."); }
                ConfigurationBackup backup = await session.TransferConfigurationAsync();
                await Task.Run(() =>
                {
                    string fullPath = Path.GetFullPath(path);
                    string temp = Path.Combine(Path.GetDirectoryName(fullPath), "." + Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        File.WriteAllText(temp, backup.ToJson());
                        File.Move(temp, fullPath, true);
                    }
                    finally
                    {
                        if (File.Exists(temp)) { File.Delete(temp); }
                    }
                });
                result = "Configuration exported to " + path;
            }
        }
        catch (Exception ex) { result = ex.Message; }
        finally
        {
            transferring = false;
            Update(getSession()?.State ?? PanelState.Empty());
            if (result != null) { message.Text = result; }
        }
    }

    private async Task ResetFactoryAsync()
    {
        BridgeSession session = getSession();
        if (session == null || !state.MaintenanceAllowed) { return; }
        if (await Ui.Confirm(this, "Factory reset",
            "Restore factory defaults? This replaces both the current settings and settings saved for power-up, including both custom paddle profiles, the power-up profile and radio mapping. This cannot be undone.", "Reset Mini") &&
            session == getSession())
        {
            lastStatus = "";
            session.ResetFactory();
        }
    }

    private async Task ShowProfilesAsync()
    {
        BridgeSession session = getSession();
        if (session == null || profileWindow != null || !state.Ready) { return; }
        if (session != getSession()) { return; }
        profileWindow = new ProfileWindow(session);
        try
        {
            await profileWindow.ShowDialog(this);
        }
        finally
        {
            profileWindow = null;
        }
    }
}
