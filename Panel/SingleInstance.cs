// Copyright (c) 2026 Paul Young, K1XM
// SPDX-License-Identifier: BSD-3-Clause
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class SingleInstance
{
    // Keep this name identical to AppMutex in the installer across releases.
    private const string Name = @"Global\SO2RMiniBridge.SingleInstance";
    private const int ErrorAlreadyExists = 183;

    internal static SafeWaitHandle TryAcquire()
    {
        // A global named mutex is visible across Windows sessions. Explicit
        // permissions allow another authenticated user or elevated Setup to
        // detect it. No ownership wait is needed: the lifetime of the kernel
        // object itself is the reservation, including during shutdown.
        const string sddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x00100001;;;AU)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out IntPtr descriptor, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        try
        {
            SecurityAttributes attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                Descriptor = descriptor,
                InheritHandle = 0
            };
            SafeWaitHandle handle = CreateMutexEx(ref attributes, Name, 0, 0x00100001);
            int error = Marshal.GetLastPInvokeError();
            if (handle.IsInvalid)
            {
                handle.Dispose();
                throw new Win32Exception(error);
            }
            if (error == ErrorAlreadyExists)
            {
                handle.Dispose();
                return null;
            }
            return handle;
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    internal static void ShowError(string message)
    {
        MessageBox(IntPtr.Zero, message, "SO2R Mini Bridge", 0x00000030);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal IntPtr Descriptor;
        internal int InheritHandle;
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out IntPtr descriptor, IntPtr size);

    [DllImport("kernel32.dll", EntryPoint = "CreateMutexExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateMutexEx(ref SecurityAttributes attributes, string name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
