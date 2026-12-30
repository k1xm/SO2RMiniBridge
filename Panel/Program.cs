// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using Avalonia;
using System.Runtime.InteropServices;

internal static class Program
{
    internal static bool NoTray { get; private set; }
    internal static volatile Action ExitRequested;

    [STAThread]
    public static int Main(string[] args)
    {
        // Reserve the Windows instance before initializing Avalonia or any
        // communication resources. Keep the handle until Main returns.
        if (OperatingSystem.IsWindows())
        {
            Microsoft.Win32.SafeHandles.SafeWaitHandle reservation;
            try
            {
                reservation = SingleInstance.TryAcquire();
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                SingleInstance.ShowError("Cannot verify that the bridge is the only running instance. Startup cancelled. " + ex.Message);
                return 1;
            }
            if (reservation == null)
            {
                SingleInstance.ShowError("SO2R Mini Bridge is already running on this computer. Close the existing instance before starting another.");
                return 1;
            }
            using (reservation)
            {
                return Run(args);
            }
        }
        // Non-Windows ports need their own system-wide reservation mechanism.
        return Run(args);
    }

    private static int Run(string[] args)
    {
        NoTray = args.Contains("--no-tray", StringComparer.OrdinalIgnoreCase);
        args = args.Where(arg => !arg.Equals("--no-tray", StringComparison.OrdinalIgnoreCase)).ToArray();
        // WinExe started from a command prompt does not normally inherit
        // the console. Attach only to an existing parent console; do not
        // create a console when launched from Explorer.
        bool console = OperatingSystem.IsWindows() && (GetConsoleCP() != 0 || AttachConsole(uint.MaxValue));
        if (console) { Console.CancelKeyPress += OnCancel; }
        try
        {
            // Reserve workers for the two blocking serial readers, writers
            // and their continuations.
            ThreadPool.GetMinThreads(out int workers, out int completions);
            if (workers < 8)
            {
                ThreadPool.SetMinThreads(8, completions);
            }
            return AppBuilder.Configure<PanelApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            if (console) { Console.CancelKeyPress -= OnCancel; }
        }
    }

    private static void OnCancel(object sender, ConsoleCancelEventArgs e)
    {
        // Same orderly shutdown path as the window X and Exit button. This
        // event is not raised on the Avalonia UI thread.
        e.Cancel = true;
        ExitRequested?.Invoke();
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetConsoleCP();
}
