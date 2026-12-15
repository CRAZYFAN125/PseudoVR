
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using WinRT;

namespace PseudoVR_Server.Network.Capture
{
    internal static class MonitorCapture
    {
        private const uint MONITORINFOF_PRIMARY = 1;

        // IID interfejsu GraphicsCaptureItem.
        private static readonly Guid GraphicsCaptureItemIid =
            new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        public static bool IsSupported()
        {
            return GraphicsCaptureSession.IsSupported();
        }

        public static IReadOnlyList<MonitorInfo> GetMonitors()
        {
            var monitors = new List<MonitorInfo>();

            Exception? callbackException = null;

            MonitorEnumProc callback = delegate (
                IntPtr hMonitor,
                IntPtr hdcMonitor,
                ref RECT monitorRect,
                IntPtr dwData)
            {
                try
                {
                    var info = new MONITORINFOEX
                    {
                        cbSize = Marshal.SizeOf<MONITORINFOEX>(),
                        szDevice = string.Empty
                    };

                    if (!GetMonitorInfoW(hMonitor, ref info))
                    {
                        callbackException = new Win32Exception(
                            Marshal.GetLastWin32Error(),
                            "GetMonitorInfoW failed."
                        );

                        return false;
                    }

                    RECT bounds = info.rcMonitor;

                    monitors.Add(new MonitorInfo(
                        monitors.Count + 1,
                        info.szDevice.TrimEnd('\0'),
                        hMonitor,
                        bounds.Left,
                        bounds.Top,
                        bounds.Right - bounds.Left,
                        bounds.Bottom - bounds.Top,
                        (info.dwFlags & MONITORINFOF_PRIMARY) != 0
                    ));

                    return true;
                }
                catch (Exception ex)
                {
                    callbackException = ex;
                    return false;
                }
            };

            bool success = EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                callback,
                IntPtr.Zero
            );

            GC.KeepAlive(callback);

            if (callbackException != null)
            {
                throw new InvalidOperationException(
                    "Failed to enumerate display monitors.",
                    callbackException
                );
            }

            if (!success)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "EnumDisplayMonitors failed."
                );
            }

            return monitors;
        }

        public static GraphicsCaptureItem CreateItemForMonitor(
            MonitorInfo monitor)
        {
            if (monitor == null)
                throw new ArgumentNullException(nameof(monitor));

            if (monitor.Handle == IntPtr.Zero)
                throw new ArgumentException(
                    "Invalid monitor handle.",
                    nameof(monitor)
                );

            if (!IsSupported())
                throw new NotSupportedException(
                    "Windows Graphics Capture is not supported."
                );

            // Pobieramy fabrykę interfejsu interop.
            var interop =
                GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();

            Guid iid = GraphicsCaptureItemIid;

            // Tworzymy obiekt przechwytujący wskazany monitor.
            interop.CreateForMonitor(
                monitor.Handle,
                ref iid,
                out IntPtr itemPointer
            );

            if (itemPointer == IntPtr.Zero)
                throw new InvalidOperationException(
                    "CreateForMonitor returned a null pointer."
                );

            try
            {
                return MarshalInspectable<GraphicsCaptureItem>.FromAbi(
                    itemPointer
                );
            }
            finally
            {
                MarshalInspectable<GraphicsCaptureItem>.DisposeAbi(
                    itemPointer
                );
            }
        }

        // COM interop interface.
        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            void CreateForWindow(
                [In] IntPtr window,
                [In] ref Guid iid,
                out IntPtr result
            );

            void CreateForMonitor(
                [In] IntPtr monitor,
                [In] ref Guid iid,
                out IntPtr result
            );
        }

        // Informacje o monitorze.
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(
            LayoutKind.Sequential,
            CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private delegate bool MonitorEnumProc(
            IntPtr hMonitor,
            IntPtr hdcMonitor,
            ref RECT lprcMonitor,
            IntPtr dwData
        );

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(
            IntPtr hdc,
            IntPtr lprcClip,
            MonitorEnumProc lpfnEnum,
            IntPtr dwData
        );

        [DllImport(
            "user32.dll",
            EntryPoint = "GetMonitorInfoW",
            CharSet = CharSet.Unicode,
            SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfoW(
            IntPtr hMonitor,
            ref MONITORINFOEX lpmi
        );
    }

    internal sealed record MonitorInfo(
        int Index,
        string DeviceName,
        IntPtr Handle,
        int X,
        int Y,
        int Width,
        int Height,
        bool IsPrimary
    );
}
