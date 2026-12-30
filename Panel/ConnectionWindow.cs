// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using System.IO.Ports;

internal sealed class ConnectionWindow : Window
{
    public ConnectionWindow(ConnectionOptions prior)
    {
        Title = "Connect to SO2R Mini";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        string[] ports = SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && int.TryParse(p.AsSpan(3), out int n) ? n : int.MaxValue)
            .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        ComboBox PortSelector(string previous, bool selectOnly = false)
        {
            return new ComboBox
            {
                ItemsSource = ports,
                SelectedItem = ports.FirstOrDefault(p => string.Equals(p, previous, StringComparison.OrdinalIgnoreCase))
                    ?? (selectOnly && ports.Length == 1 ? ports[0] : null),
                Width = 170,
                PlaceholderText = "Select port"
            };
        }
        ComboBox mini = PortSelector(prior?.Mini, true);
        TransportMode[] modes = Enum.GetValues<TransportMode>();
        ComboBox mode = new() { ItemsSource = modes.Select(m => m.DisplayName()).ToArray(), SelectedIndex = Array.IndexOf(modes, prior?.Mode ?? TransportMode.Manual), Width = 170 };
        ComboBox ot = PortSelector(prior?.OtrspPort);
        ComboBox wk = PortSelector(prior?.WinkeyPort);
        TextBox otTcp = IntegerBox.Create(170);
        TextBox wkTcp = IntegerBox.Create(170);
        otTcp.Text = (prior?.OtrspTcpPort ?? ConnectionOptions.DefaultOtrspTcpPort).ToString();
        wkTcp.Text = (prior?.WinkeyTcpPort ?? ConnectionOptions.DefaultWinkeyTcpPort).ToString();
        StackPanel tcpFields = new()
        {
            Spacing = 7, Children = { Ui.Row(Ui.Text("OTRSP TCP port", width: 135), otTcp),
                Ui.Row(Ui.Text("Keyer TCP port", width: 135), wkTcp) }
        };
        TextBlock info = new() { TextWrapping = TextWrapping.Wrap };
        TextBlock error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        StackPanel serialFields = new()
        {
            Spacing = 7, Children = { Ui.Row(Ui.Text("OTRSP", width: 135), ot), Ui.Row(Ui.Text("Keyer", width: 135), wk) }
        };
        void Update()
        {
            TransportMode selected = modes[Math.Max(0, mode.SelectedIndex)];
            serialFields.IsVisible = selected == TransportMode.Serial;
            tcpFields.IsVisible = selected == TransportMode.Tcp;
            error.Text = "";
            info.Text = selected switch
            {
                TransportMode.Serial => "Use the bridge ends of two existing virtual COM pairs (OTRSP 9600, keyer (WinKey protocol) 1200). Start the logger after both ports report ready.",
                TransportMode.Tcp => "Use these port numbers in the logger with address 127.0.0.1.",
                TransportMode.Pipes => "Windows named pipes: OTRSP_DEVICE and WINKEY_DEVICE.",
                _ => "No logger endpoints."
            };
        }
        mode.SelectionChanged += (_, _) => Update();
        Button accept = new() { Content = "Connect", IsDefault = true };
        Button cancel = Ui.Button("Cancel", () => Close(null));
        cancel.IsCancel = true;
        accept.Click += (_, _) =>
        {
            try
            {
                ConnectionOptions selected = new(mini.SelectedItem as string ?? "", modes[Math.Max(0, mode.SelectedIndex)],
                    ot.SelectedItem as string ?? "", wk.SelectedItem as string ?? "");
                if (selected.Mode == TransportMode.Tcp)
                {
                    if (!int.TryParse(otTcp.Text, out int otNumber) || !int.TryParse(wkTcp.Text, out int wkNumber))
                    {
                        throw new ArgumentException("Enter both TCP port numbers.");
                    }
                    selected = selected with { OtrspTcpPort = otNumber, WinkeyTcpPort = wkNumber };
                }
                else if (prior != null)
                {
                    selected = selected with { OtrspTcpPort = prior.OtrspTcpPort, WinkeyTcpPort = prior.WinkeyTcpPort };
                }
                selected.Validate();
                Close(selected);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 10,
            Children =
            {
                Ui.Row(Ui.Text("Mini port", width: 135), mini),
                Ui.Row(Ui.Text("Logger transport", width: 135), mode),
                serialFields, tcpFields, info, error, Ui.Row(cancel, accept)
            }
        };
        Update();
        if (ports.Length == 0)
        {
            error.Text = "No serial ports found. Reopen this dialog after connecting the Mini.";
            accept.IsEnabled = false;
        }
    }
}
