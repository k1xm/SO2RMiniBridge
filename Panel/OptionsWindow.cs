// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

internal sealed record StartupOptions(bool ConnectOnStartup, bool ShowTrayIcon, bool MinimizeOnStartup, bool AlwaysOnTop);

internal sealed class OptionsWindow : Window
{
    public OptionsWindow(PanelPreferences current, bool supportsTray, string firmware)
    {
        Title = "Bridge Options";
        Width = 405;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CheckBox connect = new() { Content = "Connect on startup", IsChecked = current.ConnectOnStartup && current.Connection != null,
            IsEnabled = current.Connection != null };
        CheckBox tray = new() { Content = "Show tray icon", IsChecked = current.ShowTrayIcon, IsEnabled = supportsTray };
        CheckBox minimize = new() { Content = "Minimize on startup", IsChecked = current.MinimizeOnStartup };
        CheckBox top = new() { Content = "Always on top", IsChecked = current.AlwaysOnTop };
        string version = typeof(PanelApp).Assembly.GetName().Version?.ToString(3) ?? "Unknown";
        string description = current.Connection == null ? "Connect to the Mini once to configure startup connection." :
            "Saved connection: " + current.Connection.Mini + " / " + current.Connection.Mode.DisplayName() +
            (current.Connection.Mode == TransportMode.Serial ? " (" + current.Connection.OtrspPort + ", " + current.Connection.WinkeyPort + ")" : "");
        Button ok = new() { Content = "OK", IsDefault = true };
        Button cancel = new() { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => Close(new StartupOptions(connect.IsChecked == true, tray.IsChecked == true, minimize.IsChecked == true, top.IsChecked == true));
        cancel.Click += (_, _) => Close(null);
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap },
                connect, tray, minimize, top,
                new TextBlock { Text = "Bridge version: " + version },
                new TextBlock { Text = "Mini firmware: " + (firmware ?? "Not connected / not yet read") },
                Ui.Row(cancel, ok)
            }
        };
    }
}
