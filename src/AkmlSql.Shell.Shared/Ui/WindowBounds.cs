#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AkmlSql.Shell.Shared.Ui
{
    /// <summary>
    /// Keeps a window inside the work area of the monitor it is on. <see cref="WindowStartupLocation.CenterOwner"/>
    /// centres a dialog on its owner, and a maximised SSMS reports a rectangle larger than the screen,
    /// so a tall dialog could open with its buttons under the taskbar.
    /// </summary>
    internal static class WindowBounds
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Monitor;
            public Rect Work;
            public uint Flags;
        }

        private const uint DefaultToNearest = 2;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        /// <summary>Moves (and if need be shrinks) a shown window so it fits its monitor's work area.</summary>
        internal static void KeepInWorkArea(Window window)
        {
            try
            {
                if (!(WorkAreaOf(window) is { } work)) return;

                if (window.ActualWidth > work.Width) window.Width = work.Width;
                if (window.ActualHeight > work.Height) window.Height = work.Height;
                var width = Math.Min(window.ActualWidth, work.Width);
                var height = Math.Min(window.ActualHeight, work.Height);
                if (window.Left + width > work.Right) window.Left = work.Right - width;
                if (window.Top + height > work.Bottom) window.Top = work.Bottom - height;
                if (window.Left < work.Left) window.Left = work.Left;
                if (window.Top < work.Top) window.Top = work.Top;
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is InvalidOperationException)
            {
                // Best effort: the window stays where Windows put it.
            }
        }

        /// <summary>
        /// For a window that sizes itself to its content (UI test 2026-12-29, SS-5): limits its height to
        /// its monitor's work area, and moves it up when it grew past the bottom edge.
        /// </summary>
        internal static void FitHeight(Window window)
        {
            try
            {
                if (!(WorkAreaOf(window) is { } work)) return;
                window.MaxHeight = Math.Max(work.Height, window.MinHeight);
                var height = Math.Min(window.ActualHeight, work.Height);
                if (window.Top + height > work.Bottom) window.Top = Math.Max(work.Top, work.Bottom - height);
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is InvalidOperationException)
            {
                // Best effort, as above.
            }
        }

        /// <summary>Test seam, per thread: the work area to use instead of the monitor's.</summary>
        [ThreadStatic]
        internal static System.Windows.Rect? WorkAreaForTests;

        /// <summary>The work area of the monitor <paramref name="window"/> is on, in its DIPs; null when it cannot be told.</summary>
        private static System.Windows.Rect? WorkAreaOf(Window window)
        {
            if (WorkAreaForTests != null) return WorkAreaForTests;
            var hwnd = new WindowInteropHelper(window).Handle;
            var source = PresentationSource.FromVisual(window);
            if (hwnd == IntPtr.Zero || source?.CompositionTarget == null || window.WindowState != WindowState.Normal) return null;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, DefaultToNearest), ref info)) return null;

            // The work area in device pixels → the window's DIPs.
            var toDip = source.CompositionTarget.TransformFromDevice;
            return new System.Windows.Rect(
                toDip.Transform(new Point(info.Work.Left, info.Work.Top)),
                toDip.Transform(new Point(info.Work.Right, info.Work.Bottom)));
        }
    }
}
