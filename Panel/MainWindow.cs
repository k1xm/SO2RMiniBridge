// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using System.IO.Ports;

internal static class Ui
{
    public static Button Button(string label, Action click, double width = double.NaN)
    {
        Button b = new() { Content = label, Width = width, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(params Control[] controls)
    {
        StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (Control c in controls) { row.Children.Add(c); }
        return row;
    }

    public static TextBlock Text(string text, double size = 13, double width = double.NaN) => new()
    {
        Text = text, FontSize = size, Width = width, VerticalAlignment = VerticalAlignment.Center
    };

    public static string OperatorText(string message)
    {
        if (message == null) { return ""; }
        return message switch
        {
            "Radio mapping confirmed in RAM. Save to EEPROM to retain it." => "Radio mapping applied. Save for Power-up to retain it.",
            "Factory defaults restored and saved to EEPROM." => "Factory defaults restored and saved for power-up.",
            "Updating RAM timing…" => "Updating timing…",
            "Comparing RAM with saved profile…" => "Comparing current timing with saved profile…",
            "Profile loaded into RAM." => "Profile loaded.",
            "Timing updated in RAM." => "Timing updated.",
            "Profile applied to RAM." => "Profile applied.",
            "Saving startup profile…" => "Saving power-up profile…",
            "Startup selection saved." => "Power-up profile saved.",
            "Custom slot readback matches. Save request and settling time complete." => "Custom profile saved and checked.",
            _ => message.Replace("WinKey", "keyer", StringComparison.OrdinalIgnoreCase)
        };
    }

    public static async Task Notify(Window owner, string title, string message)
    {
        Window dialog = new()
        {
            Title = title, Width = 390, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Button ok = new() { Content = "OK", IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 14,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, ok }
        };
        await dialog.ShowDialog(owner);
    }

    public static async Task<bool> Confirm(Window owner, string title, string message, string affirmative)
    {
        Window dialog = new()
        {
            Title = title, Width = 390, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Button yes = new() { Content = affirmative };
        Button no = new() { Content = "Cancel" };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 14,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, Row(no, yes) }
        };
        return await dialog.ShowDialog<bool>(owner);
    }
}

internal sealed class MainWindow : Window
{
    private readonly Action<int> shutdown;
    private readonly bool supportsTray;
    private readonly Action<PanelState> updateTray;
    private readonly Action<bool> setTrayEnabled;
    private string trayError;
    private readonly PanelPreferencesStore preferencesStore;
    private PanelPreferences preferences;
    private string preferencesError;
    private string connectionError;
    private bool autoConnecting;
    private bool optionsOpen;
    private readonly DispatcherTimer timer;
    private readonly TextBlock status = Ui.Text("Disconnected");
    private readonly TextBlock activity = Ui.Text("", 11);
    private readonly TextBlock speedOwner = Ui.Text("—", 15);
    private readonly TextBlock speedSource = Ui.Text("");
    private readonly TextBox speedInput = IntegerBox.Create(50);
    private readonly TextBlock speedUnits = Ui.Text("WPM");
    private readonly Button speedSet;
    private BridgeSession speedSession;
    private int? lastSpeedValue;
    private bool lastSpeedEditable;
    private double wheelRemainder;
    private readonly Button tx1, tx2, rx1, rx2, stereo, connect, setup, diagnostics;
    private readonly IBrush txColor = new SolidColorBrush(Color.Parse("#B83B35"));
    private readonly IBrush rxColor = new SolidColorBrush(Color.Parse("#247A64"));
    private readonly IBrush white = Brushes.White;
    private readonly DiagnosticLog diagnosticLog = new();
    private BridgeSession session;
    private ConnectionOptions options;
    private DeviceWindow deviceWindow;
    private DiagnosticWindow diagnosticWindow;
    private bool exiting;
    private bool exitRequested;

    public MainWindow(Action<int> shutdown, bool supportsTray, Action<PanelState> updateTray, Action<bool> setTrayEnabled, PanelPreferencesStore preferencesStore, PanelPreferences preferences, string preferencesError)
    {
        this.shutdown = shutdown;
        this.supportsTray = supportsTray;
        this.updateTray = updateTray;
        this.setTrayEnabled = setTrayEnabled;
        this.preferencesStore = preferencesStore;
        this.preferences = preferences;
        this.preferencesError = preferencesError;
        options = preferences.Connection;
        Topmost = preferences.AlwaysOnTop;
        Title = "SO2R Mini";
        ShowInTaskbar = true;
        Width = 340;
        MinWidth = 340;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        tx1 = Ui.Button("1", () => session?.Radio("TX1"));
        tx2 = Ui.Button("2", () => session?.Radio("TX2"));
        rx1 = Ui.Button("1", () => session?.Radio("RX1"));
        rx2 = Ui.Button("2", () => session?.Radio("RX2"));
        stereo = Ui.Button("Stereo", () => session?.Radio("RX1S"));
        speedSet = Ui.Button("Set", SetSpeed);
        speedOwner.FontWeight = FontWeight.Bold;
        ToolTip.SetTip(speedOwner, "Normal operating speed reported by the Mini. Temporary buffered macro speeds are not shown. Use the mouse wheel here when manual speed control is available.");
        ToolTip.SetTip(speedInput, "Enter a speed within the operator's speed limits, then press Enter or Set. The mouse wheel adjusts by 1 WPM per step.");
        speedInput.TextChanged += (_, _) => UpdateSpeedButton();
        speedInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && speedInput.IsEnabled)
            {
                SetSpeed();
                e.Handled = true;
            }
        };
        connect = Ui.Button("Connect", () => _ = ConnectAsync(), 90);
        setup = Ui.Button("Mini Settings", ShowSettings);
        Button bridgeOptions = Ui.Button("Bridge Options", () => _ = ShowOptionsAsync());
        diagnostics = Ui.Button("Log", ShowDiagnostics, 60);
        Button exit = Ui.Button("Exit", () => _ = ExitAsync(), 60);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        activity.TextTrimming = TextTrimming.CharacterEllipsis;
        activity.Height = 18;

        // All radio rows share the same three columns; the outer grid
        // also aligns the right edge of Stereo with Exit.
        Grid RadioRow(string label, Button first, Button second, Button third = null)
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("35,6,*,6,*,6,*") };
            row.Children.Add(Ui.Text(label));
            foreach (Button button in new[] { first, second, third })
            {
                if (button == null) { continue; }
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                Grid.SetColumn(button, button == first ? 2 : button == second ? 4 : 6);
                row.Children.Add(button);
            }
            return row;
        }
        Grid commands = new() { ColumnDefinitions = new ColumnDefinitions("90,6,*,6,*"), Children = { connect, setup, bridgeOptions } };
        setup.HorizontalAlignment = bridgeOptions.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(setup, 2);
        Grid.SetColumn(bridgeOptions, 4);
        Grid footer = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { diagnostics, exit } };
        Grid.SetColumn(exit, 2);

        StackPanel speedRow = Ui.Row(Ui.Text("Speed", width: 45), speedInput, speedUnits, speedSet, speedOwner, speedSource);
        // A transparent background makes the entire speed row a wheel
        // target, including its otherwise empty space. Tunnel so a focused
        // text box does not consume the wheel before the parent handles it.
        speedRow.Background = Brushes.Transparent;
        speedRow.Height = 34;
        speedRow.AddHandler(InputElement.PointerWheelChangedEvent, SpeedWheel, RoutingStrategies.Tunnel);

        Content = new StackPanel
        {
            Margin = new Thickness(10), Spacing = 6,
            Children =
            {
                status,
                RadioRow("TX", tx1, tx2),
                RadioRow("RX", rx1, rx2, stereo),
                speedRow,
                commands,
                footer,
                activity
            }
        };
        RestorePosition();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
        timer.Tick += (_, _) => Update();
        timer.Start();
        Closing += (_, e) =>
        {
            if (exiting) { return; }
            e.Cancel = true;
            // Leave the Closing event before requesting explicit shutdown.
            Dispatcher.UIThread.Post(() => _ = ExitAsync());
        };
        Update();
    }

    public void ShowPanel()
    {
        if (exitRequested) { return; }
        if (!IsVisible) { Show(); }
        if (WindowState == WindowState.Minimized) { WindowState = WindowState.Normal; }
        Activate();
    }

    public void SetTrayError(string message)
    {
        // A notification-area error is informational. It must not change
        // whether the taskbar window is minimized or restored.
        trayError = message;
    }

    private void RestorePosition()
    {
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (preferences.Position is not WindowLocation location)
        {
            return;
        }
        // Positions are physical pixels, including negative coordinates
        // for monitors to the left of the primary. Require the title
        // area to be reachable after a monitor/layout change.
        if (Screens == null) { return; }
        foreach (var screen in Screens.All)
        {
            PixelRect area = screen.WorkingArea;
            if (location.X >= area.X && location.Y >= area.Y &&
                (long)location.X + 100 <= (long)area.X + area.Width &&
                (long)location.Y + 35 <= (long)area.Y + area.Height)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(location.X, location.Y);
                return;
            }
        }
    }

    private void RememberPosition()
    {
        // Never record the minimized sentinel or a hidden window's
        // placement. Only normal-state on-screen movement is saved.
        if (IsVisible && WindowState == WindowState.Normal)
        {
            WindowLocation location = new(Position.X, Position.Y);
            if (preferences.Position != location)
            {
                preferences = preferences with { Position = location };
            }
        }
    }

    private bool SavePreferences()
    {
        RememberPosition();
        return preferencesStore.Save(preferences, out preferencesError);
    }

    public async Task ShowOptionsAsync()
    {
        if (optionsOpen || exitRequested) { return; }
        optionsOpen = true;
        try
        {
            ShowPanel();
            OptionsWindow dialog = new(preferences, supportsTray, session?.State.Firmware);
            StartupOptions next = await dialog.ShowDialog<StartupOptions>(this);
            if (next != null && !exitRequested)
            {
                preferences = preferences with { ConnectOnStartup = next.ConnectOnStartup,
                    ShowTrayIcon = next.ShowTrayIcon, MinimizeOnStartup = next.MinimizeOnStartup,
                    AlwaysOnTop = next.AlwaysOnTop };
                Topmost = next.AlwaysOnTop;
                SavePreferences();
                setTrayEnabled(preferences.ShowTrayIcon);
                Update();
            }
        }
        finally
        {
            optionsOpen = false;
        }
    }

    // Called once by the application, after the tray and UI lifetime are
    // initialized. No automatic retry and no lookup of substitute ports.
    public void StartAutomatically()
    {
        if (!preferences.ConnectOnStartup || exitRequested || exiting || session?.State.Running == true) { return; }
        if (options == null)
        {
            connectionError = "No saved connection. Select Connect.";
            ShowPanel();
            Update();
            return;
        }
        try
        {
            StartConnection(options, true);
        }
        catch (Exception ex)
        {
            autoConnecting = false;
            connectionError = "Startup connection failed: " + ex.Message;
            ShowPanel();
            Update();
        }
    }

    private void StartConnection(ConnectionOptions next, bool startup)
    {
        next.ValidateAvailablePorts(SerialPort.GetPortNames());
        connectionError = null;
        options = next;
        autoConnecting = startup;
        session = new BridgeSession(next, SpeedChanged, diagnosticLog);
        if (!startup)
        {
            preferences = preferences with { Connection = next };
            SavePreferences();
        }
        Update();
    }

    private async Task ConnectAsync()
    {
        if (exitRequested) { return; }
        if (session?.State.Running == true)
        {
            autoConnecting = false;
            session.RequestShutdown();
            Update();
            return;
        }
        try
        {
            ConnectionWindow dialog = new(options);
            ConnectionOptions next = await dialog.ShowDialog<ConnectionOptions>(this);
            if (next == null || exitRequested) { return; }
            StartConnection(next, false);
        }
        catch (Exception ex)
        {
            connectionError = ex.Message;
            Update();
        }
    }

    // Called on the Mini dispatcher. Only the UI thread accesses controls.
    // Read the latest snapshot when dispatched, not a potentially stale value.
    private void SpeedChanged(BridgeSession source)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (exitRequested || session != source || source.ShutdownRequested) { return; }
            PanelState current = source.State;
            UpdateSpeed(current, current.Ready && !current.Faulted);
        });
    }

    private void SetSpeed()
    {
        BridgeSession current = session;
        if (current != null && speedInput.IsEnabled && int.TryParse(speedInput.Text, out int wpm))
        {
            current.QueueManualSpeed(wpm);
        }
    }

    private void SpeedWheel(object sender, PointerWheelEventArgs e)
    {
        BridgeSession current = session;
        if (!speedInput.IsVisible || !speedInput.IsEnabled || current == null || current.ShutdownRequested)
        {
            wheelRemainder = 0;
            return;
        }
        // Preserve fractional wheel deltas from high-resolution devices.
        // One full wheel step is one WPM; the latest target is coalesced
        // with any unconfirmed write rather than using stale display text.
        wheelRemainder += e.Delta.Y;
        int steps = (int)wheelRemainder;
        wheelRemainder -= steps;
        if (steps != 0 && current.QueueManualSpeed(steps, relative: true))
        {
            // The wheel replaces unapplied typed input. The displayed
            // number will still follow confirmed readback, not the target.
            speedInput.Text = lastSpeedValue?.ToString() ?? "";
        }
        e.Handled = true;
    }

    private void UpdateSpeedButton()
    {
        PanelState current = session?.State;
        speedSet.IsEnabled = speedInput.IsEnabled && current != null && !session.ShutdownRequested &&
            PanelSettings.TrySpeedLimits(current.Settings, out int minimum, out int maximum) &&
            int.TryParse(speedInput.Text, out int edit) && edit >= minimum && edit <= maximum;
    }

    private void UpdateSpeed(PanelState s, bool ready)
    {
        int? preset = s.Settings.TryGetValue("VSPEED", out int wpm) ? wpm : null;
        int? confirmed = s.SpeedSource == 'M' && s.ActualWpm.HasValue ? s.ActualWpm : preset;
        // Keep the editor present during a settings operation, but do not
        // offer local speed control when a pot or the logger owns speed.
        bool editable = ready && !s.Winkey && !s.Recovering && !s.Transition && s.HasPot == false;
        if (speedSession != session || editable != lastSpeedEditable)
        {
            wheelRemainder = 0;
        }
        if (speedSession != session || editable != lastSpeedEditable ||
            (confirmed != lastSpeedValue && (!speedInput.IsFocused || speedInput.Text == lastSpeedValue?.ToString())))
        {
            speedInput.Text = confirmed?.ToString() ?? "";
        }
        speedSession = session;
        lastSpeedEditable = editable;
        lastSpeedValue = confirmed;
        speedInput.IsVisible = speedUnits.IsVisible = speedSet.IsVisible = editable;
        speedInput.IsEnabled = editable && s.SpeedManual && session != null && !session.ShutdownRequested &&
            (!s.DeviceBusy || session.ManualSpeedInFlight) && preset.HasValue && PanelSettings.TrySpeedLimits(s.Settings, out _, out _);
        UpdateSpeedButton();
        string owner = s.SpeedSource switch
        {
            'P' => "Pot",
            'L' => "Logger",
            'M' => "Manual",
            _ => s.Winkey ? "Logger" : s.HasPot == true ? "Pot" : "Manual"
        };
        speedSource.IsVisible = ready && !editable;
        speedSource.Text = "· " + owner;
        if (!ready)
        {
            speedOwner.Text = "—";
        }
        else if (s.ActualWpm is int actual)
        {
            speedOwner.Text = editable ? $"Current: {actual}" : $"{actual} WPM";
        }
        else
        {
            // VSPEED is a preset, not a live speed report on older firmware.
            speedOwner.Text = editable ? (preset.HasValue ? $"Preset: {preset}" : "Preset unavailable") : "WPM unavailable";
        }
    }

    private string ConnectionStatus(PanelState s, bool disconnecting)
    {
        if (s.ConnectionIssue != null) { return Ui.OperatorText(s.ConnectionIssue); }
        if (s.Faulted || !s.Running) { return Ui.OperatorText(s.Message); }
        if (disconnecting) { return "Disconnecting…"; }
        if (!s.Ready) { return "Connecting…"; }
        if (s.Recovering) { return "Releasing keyer control…"; }
        if (s.Transition) { return "Opening logger connections…"; }
        if (s.Message.Contains("declined", StringComparison.OrdinalIgnoreCase) || s.Message == "Manual radio control unavailable.")
        {
            return Ui.OperatorText(s.Message);
        }
        if (s.SpeedManual && (s.DeviceMessage is "Setting not confirmed by Mini." or "Speed outside the current operator limits."))
        {
            return s.DeviceMessage;
        }
        if (options?.Mode == TransportMode.Manual) { return "Ready"; }
        // Serial virtual pairs are opened by the bridge. Unlike TCP and
        // pipes, this cannot establish whether the logger has opened its ends.
        if (options?.Mode == TransportMode.Serial && s.Logger && s.Winkey) { return "Logger ports ready"; }
        if (s.Logger && s.Winkey) { return "Logger connected"; }
        if (s.Logger) { return "OTRSP connected"; }
        if (s.Winkey) { return "Keyer connected"; }
        return "Waiting for logger";
    }

    private void Highlight(Button button, bool selected, IBrush color)
    {
        IBrush background = selected ? color : Brushes.Gainsboro;
        IBrush foreground = selected ? white : Brushes.Black;
        IBrush border = selected ? color : Brushes.Gray;
        if (ReferenceEquals(button.Background, background) && ReferenceEquals(button.Foreground, foreground))
        {
            return;
        }
        button.Background = background;
        button.Foreground = foreground;
        button.BorderBrush = border;
        button.BorderThickness = new Thickness(1);
        button.FontWeight = selected ? FontWeight.Bold : FontWeight.Normal;
        // Fluent uses separate resources for pointer, pressed and disabled
        // states. Preserve the confirmed radio indication in every state.
        foreach (string suffix in new[] { "PointerOver", "Pressed", "Disabled" })
        {
            button.Resources["ButtonBackground" + suffix] = background;
            button.Resources["ButtonForeground" + suffix] = foreground;
            button.Resources["ButtonBorderBrush" + suffix] = border;
        }
    }

    private void Update()
    {
        if (exitRequested) { return; }
        PanelState s = session?.State ?? PanelState.Empty();
        bool ready = s.Ready && !s.Faulted;
        bool disconnecting = s.Running && session?.ShutdownRequested == true;
        // Immediately suppress manual control while the dispatcher catches
        // up with our priority request, even before its next snapshot.
        if (disconnecting && !s.Transition)
        {
            s = s with { Transition = true };
        }
        if (autoConnecting && (!s.Running || (ready && !s.Transition)))
        {
            autoConnecting = false;
            bool listenersExpected = options.Mode != TransportMode.Manual;
            if (!ready || (listenersExpected && !s.Endpoints))
            {
                connectionError = "Startup connection: " + s.Message;
                ShowPanel();
            }
        }
        RememberPosition();
        status.Text = !s.Running ? "Disconnected" : disconnecting ? "Disconnecting…" : !ready ? "Connecting…" :
            s.Transition || s.Recovering ? "Changing connection…" :
            (s.Logger ? "Logger controls TX/RX" : "Manual TX/RX");
        connect.Content = s.Running ? "Disconnect" : "Connect";
        connect.IsEnabled = !disconnecting && !exitRequested;
        foreach (Button button in new[] { tx1, tx2, rx1, rx2, stereo })
        {
            button.IsEnabled = s.RadioManual;
        }
        Highlight(tx1, ready && s.Tx == "TX1", txColor);
        Highlight(tx2, ready && s.Tx == "TX2", txColor);
        Highlight(rx1, ready && s.Rx == "RX1", rxColor);
        Highlight(rx2, ready && s.Rx == "RX2", rxColor);
        Highlight(stereo, ready && s.Rx != null && s.Rx.Length == 4, rxColor);
        UpdateSpeed(s, ready);
        setup.IsEnabled = ready && !s.Transition;
        diagnostics.IsEnabled = session != null;
        RecordingState recording = session?.Diagnostics.State;
        string nextStatus = connectionError ?? preferencesError ?? trayError ??
            (recording?.Error == true ? recording.Message : ConnectionStatus(s, disconnecting));
        if (activity.Text != nextStatus)
        {
            activity.Text = nextStatus;
            ToolTip.SetTip(activity, nextStatus);
        }
        updateTray(s);
        deviceWindow?.Update(s);
    }

    public void ShowSettings()
    {
        ShowPanel();
        if (session?.State.Ready != true || session.ShutdownRequested || exitRequested) { return; }
        if (deviceWindow == null)
        {
            deviceWindow = new DeviceWindow(() => session);
            deviceWindow.Closed += (_, _) => deviceWindow = null;
            deviceWindow.Show(this);
        }
        else { deviceWindow.Show(); deviceWindow.Activate(); }
    }

    private void ShowDiagnostics()
    {
        if (session == null) { return; }
        if (diagnosticWindow == null)
        {
            diagnosticWindow = new DiagnosticWindow(() => session);
            diagnosticWindow.Closed += (_, _) => diagnosticWindow = null;
            diagnosticWindow.Show(this);
        }
        else { diagnosticWindow.Show(); diagnosticWindow.Activate(); }
    }

    public async Task ExitAsync()
    {
        if (exiting || exitRequested) { return; }
        exitRequested = true;
        try
        {
            timer.Stop();
            RememberPosition();
            status.Text = "Exiting…";
            BridgeSession current = session;
            current?.RequestShutdown();
            IsEnabled = false;
            if (current?.State.Running == true)
            {
                // Do not require DXLog to close or allow a stalled driver
                // to keep the application alive indefinitely.
                for (int i = 0; i < 80 && current.State.Running; i++)
                {
                    await Task.Delay(100);
                }
                if (current.State.Running)
                {
                    System.Diagnostics.Trace.WriteLine("SO2R Mini: shutdown timed out; reset the Mini before reconnecting.");
                }
            }
            if (!SavePreferences())
            {
                System.Diagnostics.Trace.WriteLine("SO2R Mini: " + preferencesError);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("SO2R Mini: " + ex.Message);
        }
        finally
        {
            exiting = true;
            shutdown(0);
        }
    }
}
