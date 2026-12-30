// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

internal sealed class PanelApp : Application
{
    private WindowsTray tray;
    private MainWindow window;

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PanelPreferencesStore store = PanelPreferencesStore.Default();
            PanelPreferences preferences = store.Load(out string error);
            bool supportsTray = OperatingSystem.IsWindows() && !Program.NoTray;
            window = new MainWindow(desktop.Shutdown, supportsTray, UpdateTray, SetTrayEnabled, store, preferences, error);
            // Always use the standard taskbar window. Starting minimized is
            // independent of notification-area support or tray preferences.
            desktop.MainWindow = window;
            if (preferences.MinimizeOnStartup)
            {
                window.WindowState = WindowState.Minimized;
            }
            SetTrayEnabled(preferences.ShowTrayIcon);
            Program.ExitRequested = () => Dispatcher.UIThread.Post(() => _ = window.ExitAsync());
            desktop.Exit += (_, _) =>
            {
                Program.ExitRequested = null;
                tray?.Dispose();
            };
            Dispatcher.UIThread.Post(window.StartAutomatically);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void SetTrayEnabled(bool enabled)
    {
        if (!enabled || Program.NoTray || !OperatingSystem.IsWindows())
        {
            tray?.Dispose();
            tray = null;
            window?.SetTrayError(null);
            return;
        }
        if (tray == null)
        {
            tray = WindowsTray.TryCreate(message => window?.SetTrayError(message), out string error);
            window?.SetTrayError(error);
        }
    }

    private void UpdateTray(PanelState state)
    {
        if (tray == null) { return; }
        string key = "off";
        if (state.Ready && !state.Faulted && (state.Tx is "TX1" or "TX2") && state.Rx != null)
        {
            string rx = state.Rx == "RX1" ? "1" : state.Rx == "RX2" ? "2" : "s";
            key = state.Tx.ToLowerInvariant() + "rx" + rx;
        }
        string tooltip = state.Ready && !state.Faulted ? $"SO2R Mini — {state.Tx} / {state.Rx}" : "SO2R Mini — disconnected or initializing";
        bool ok = tray.Update(key, tooltip);
        window?.SetTrayError(ok ? null : tray.Error);
    }
}
