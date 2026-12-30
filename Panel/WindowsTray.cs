// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System.Runtime.InteropServices;
using Avalonia.Threading;

// Windows-only implementation. A successful Shell_NotifyIcon call, not
// simply the existence of an Avalonia object, confirms the status icon.
// The icon does not control the taskbar window.
internal sealed class WindowsTray : IDisposable
{
    private const uint Add = 0, Modify = 1, Delete = 2;
    private readonly Action<string> failure;
    private readonly WindowProcedure procedure;
    private readonly Dictionary<string, IntPtr> icons = new();
    private readonly string className = "SO2RMiniTray_" + Guid.NewGuid().ToString("N");
    private readonly IntPtr instance;
    private readonly uint taskbarCreated;
    private IntPtr hwnd;
    private bool classRegistered;
    private bool registered;
    private bool disposed;
    private string key = "off";
    private string tooltip = "SO2R Mini — disconnected";
    private long lastCheck;
    public string Error { get; private set; }

    private WindowsTray(Action<string> failure)
    {
        this.failure = failure;
        procedure = OnMessage;
        instance = GetModuleHandleW(null);
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    }

    public static WindowsTray TryCreate(Action<string> failure, out string error)
    {
        error = null;
        if (!OperatingSystem.IsWindows()) { return null; }
        WindowsTray tray = new(failure);
        try
        {
            WindowClass cls = new()
            {
                Size = (uint)Marshal.SizeOf<WindowClass>(),
                Procedure = tray.procedure,
                Instance = tray.instance,
                ClassName = tray.className
            };
            if (RegisterClassExW(ref cls) == 0)
            {
                throw new InvalidOperationException("Cannot register tray window: " + Marshal.GetLastWin32Error());
            }
            tray.classRegistered = true;
            // A hidden top-level window receives Explorer's TaskbarCreated
            // broadcast; a message-only window would not.
            tray.hwnd = CreateWindowExW(0, tray.className, "SO2R Mini tray", 0, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, tray.instance, IntPtr.Zero);
            if (tray.hwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException("Cannot create tray window: " + Marshal.GetLastWin32Error());
            }
            if (!tray.EnsureRegistered())
            {
                throw new InvalidOperationException(tray.Error);
            }
            return tray;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            tray.Dispose();
            return null;
        }
    }

    private IntPtr Icon()
    {
        if (!icons.TryGetValue(key, out IntPtr icon))
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", key + ".ico");
            icon = LoadImageW(IntPtr.Zero, path, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0x10);
            if (icon == IntPtr.Zero)
            {
                throw new InvalidOperationException("Cannot load tray icon: " + path);
            }
            icons.Add(key, icon);
        }
        return icon;
    }

    // Verify even if the displayed state did not change. Retry ADD if
    // the shell has lost the previous registration.
    public bool EnsureRegistered()
    {
        if (disposed) { return false; }
        lastCheck = Environment.TickCount64;
        try
        {
            NotifyData data = new()
            {
                Size = (uint)Marshal.SizeOf<NotifyData>(),
                Window = hwnd,
                Id = 1,
                Flags = 6, // NIF_ICON | NIF_TIP (status display only)
                Icon = Icon(),
                Tip = tooltip.Length > 127 ? tooltip[..127] : tooltip,
                Info = "",
                InfoTitle = ""
            };
            // Try MODIFY first even after an earlier failure: the shell
            // may have accepted a stale registration.
            registered = Shell_NotifyIconW(Modify, ref data) || Shell_NotifyIconW(Add, ref data);
            Error = registered ? null : "Windows did not accept the tray icon.";
        }
        catch (Exception ex)
        {
            registered = false;
            Error = ex.Message;
        }
        return registered;
    }

    public bool Update(string nextKey, string nextTooltip)
    {
        bool changed = nextKey != key || nextTooltip != tooltip;
        key = nextKey;
        tooltip = nextTooltip;
        if (changed || Environment.TickCount64 - lastCheck >= 2000)
        {
            return EnsureRegistered();
        }
        return registered;
    }

    private IntPtr OnMessage(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (disposed) { return DefWindowProcW(window, msg, wParam, lParam); }
        if (taskbarCreated != 0 && msg == taskbarCreated)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!disposed && !EnsureRegistered()) { failure(Error); }
            });
            return IntPtr.Zero;
        }
        return DefWindowProcW(window, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) { return; }
        disposed = true;
        if (hwnd != IntPtr.Zero)
        {
            NotifyData data = new()
            {
                Size = (uint)Marshal.SizeOf<NotifyData>(), Window = hwnd, Id = 1,
                Tip = "", Info = "", InfoTitle = ""
            };
            Shell_NotifyIconW(Delete, ref data);
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
        }
        foreach (IntPtr icon in icons.Values) { DestroyIcon(icon); }
        icons.Clear();
        if (classRegistered) { UnregisterClassW(className, instance); }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProcedure(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        [MarshalAs(UnmanagedType.FunctionPtr)] public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string MenuName, ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id, Flags, Callback;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public IntPtr BalloonIcon;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool UnregisterClassW(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string cls, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotifyData data);
}
