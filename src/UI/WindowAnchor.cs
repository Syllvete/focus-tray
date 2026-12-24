using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace FocusTray.UI
{
    internal struct WorkAreaDip
    {
        public double Left;
        public double Top;
        public double Right;
        public double Bottom;
    }

    internal static class WindowAnchor
    {
        private const uint MONITOR_DEFAULTTONEAREST = 2u;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        public static WorkAreaDip GetWorkAreaForAnchor(Visual visual, TrayIconHost.RECT? trayIconRect, out double scaleX)
        {
            POINT probePt;
            if (trayIconRect.HasValue)
            {
                probePt = new POINT
                {
                    x = (trayIconRect.Value.left + trayIconRect.Value.right) / 2,
                    y = (trayIconRect.Value.top + trayIconRect.Value.bottom) / 2
                };
            }
            else if (!GetCursorPos(out probePt))
            {
                probePt = new POINT { x = 0, y = 0 };
            }

            IntPtr hMon = MonitorFromPoint(probePt, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
            DpiScale dpi = VisualTreeHelper.GetDpi(visual);
            scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            if (GetMonitorInfoW(hMon, ref mi))
            {
                return new WorkAreaDip
                {
                    Left = mi.rcWork.left / scaleX,
                    Top = mi.rcWork.top / scaleY,
                    Right = mi.rcWork.right / scaleX,
                    Bottom = mi.rcWork.bottom / scaleY
                };
            }

            return new WorkAreaDip
            {
                Left = SystemParameters.WorkArea.Left,
                Top = SystemParameters.WorkArea.Top,
                Right = SystemParameters.WorkArea.Right,
                Bottom = SystemParameters.WorkArea.Bottom
            };
        }

        public static double ComputeHorizontalLeft(WorkAreaDip work, TrayIconHost.RECT? trayIconRect, double scaleX, double width, double margin)
        {
            double targetLeft = trayIconRect.HasValue
                ? (((trayIconRect.Value.left + trayIconRect.Value.right) / 2.0) / scaleX) - (width / 2.0)
                : work.Right - width - margin;

            double minLeft = work.Left + margin;
            double maxLeft = work.Right - width - margin;
            return Math.Max(minLeft, Math.Min(maxLeft, targetLeft));
        }

        public static double ComputeVerticalTop(WorkAreaDip work, double height, double margin)
        {
            double targetTop = work.Bottom - height - margin;
            return Math.Max(work.Top + margin, targetTop);
        }
    }
}
