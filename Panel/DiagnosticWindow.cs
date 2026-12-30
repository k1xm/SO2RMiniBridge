// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

internal sealed class DiagnosticWindow : Window
{
    private readonly Func<BridgeSession> getSession;
    private readonly TextBox log = new() { AcceptsReturn = true, IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.NoWrap };
    private readonly CheckBox trace = new() { Content = "Detailed Keyer I/O" };
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock recording = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button save, record, stop, clear;
    private readonly DispatcherTimer timer;
    private bool choosingFile;

    public DiagnosticWindow(Func<BridgeSession> getSession)
    {
        this.getSession = getSession;
        Title = "Bridge Diagnostic Log";
        Width = 810;
        Height = 470;
        trace.IsChecked = getSession()?.DetailedTrace == true;
        trace.Click += (_, _) => { if (getSession() is BridgeSession s) { s.DetailedTrace = trace.IsChecked == true; } };
        Button refresh = Ui.Button("Refresh", Refresh);
        Button copy = Ui.Button("Copy all", () => _ = CopyAsync());
        clear = Ui.Button("Clear Log", ClearLog);
        save = Ui.Button("Save log…", () => _ = SaveAsync(false));
        record = Ui.Button("Record…", () => _ = SaveAsync(true));
        stop = Ui.Button("Stop recording", () => _ = StopAsync());
        DockPanel panel = new() { Margin = new Thickness(12), LastChildFill = true };
        StackPanel header = new()
        {
            Spacing = 6, Children = { Ui.Row(refresh, copy, save, clear, trace), Ui.Row(record, stop),
                message, recording }
        };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(log);
        Content = panel;

        // Only the PC-side recording status is refreshed periodically.
        // The diagnostic text remains a snapshot until Refresh or Copy.
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => UpdateControls();
        Closed += (_, _) => timer.Stop();
        Refresh();
        timer.Start();
    }

    private void UpdateControls()
    {
        BridgeSession session = getSession();
        RecordingState state = session?.Diagnostics.State;
        trace.IsChecked = session?.DetailedTrace == true;
        clear.IsEnabled = session != null && !choosingFile;
        save.IsEnabled = session != null && !choosingFile;
        record.IsEnabled = session?.State.Running == true && !session.ShutdownRequested && state?.Active != true && !choosingFile;
        stop.IsEnabled = state?.Active == true && !state.Stopping;
        recording.Text = state?.Message ?? "";
        recording.IsVisible = !string.IsNullOrEmpty(recording.Text);
    }

    private void Refresh()
    {
        string[] lines = getSession()?.Trace ?? Array.Empty<string>();
        log.Text = string.Join(Environment.NewLine, lines);
        log.CaretIndex = log.Text.Length;
        message.Text = $"Showing {lines.Length:N0} records (last {DiagnosticLog.HistoryLimit:N0} retained).";
        UpdateControls();
    }

    private void ClearLog()
    {
        BridgeSession session = getSession();
        if (session == null) { return; }
        session.Diagnostics.ClearHistory();
        Refresh();
    }

    private async Task CopyAsync()
    {
        Refresh();
        try
        {
            if (Clipboard != null)
            {
                await Clipboard.SetTextAsync(log.Text ?? "");
                message.Text = "Copied diagnostic records.";
            }
        }
        catch (Exception ex) { message.Text = "Copy failed: " + ex.Message; }
    }

    private async Task SaveAsync(bool continuous)
    {
        BridgeSession session = getSession();
        if (session == null || choosingFile) { return; }
        choosingFile = true;
        UpdateControls();
        try
        {
            using IStorageFile file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = continuous ? "Record diagnostic log" : "Save diagnostic log",
                SuggestedFileName = $"SO2RMini-{DateTime.Now:yyyyMMdd-HHmmss}.log",
                DefaultExtension = "log",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[] { new FilePickerFileType("Log files") { Patterns = new[] { "*.log" } } }
            });
            if (file == null) { return; }
            string path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
            {
                message.Text = "Select a local file.";
                return;
            }
            if (!continuous)
            {
                string[] lines = session.Trace;
                // FileShare.Read prevents an export from truncating a file
                // already being used by the continuous writer.
                await Task.Run(async () =>
                {
                    using StreamWriter writer = new(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, useAsync: true));
                    foreach (string line in lines) { await writer.WriteLineAsync(line); }
                });
                message.Text = $"Saved {lines.Length:N0} records to {path}";
            }
            else
            {
                if (getSession() != session || !session.State.Running || session.ShutdownRequested)
                {
                    message.Text = "The connection ended before recording started.";
                    return;
                }
                Stream output = await Task.Run(() => new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, useAsync: true));
                if (!session.Diagnostics.Start(output, path))
                {
                    output.Dispose();
                    message.Text = "Recording could not start: the session ended or a recording is already open.";
                }
                else
                {
                    message.Text = "Recording includes the currently retained history and subsequent records.";
                }
            }
        }
        catch (Exception ex) { message.Text = "Log file error: " + ex.Message; }
        finally
        {
            choosingFile = false;
            UpdateControls();
        }
    }

    private async Task StopAsync()
    {
        BridgeSession session = getSession();
        if (session == null) { return; }
        Task finished = session.Diagnostics.Stop();
        UpdateControls();
        await finished;
        UpdateControls();
    }
}
