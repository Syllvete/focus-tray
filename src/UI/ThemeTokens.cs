using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace FocusTray.UI
{
    internal static class ThemeTokens
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_NONE = 1;
        private const int DWMSBT_TRANSIENTWINDOW = 3; // Win11 Acrylic

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

        // System-derived state
        public static bool IsWindows11 { get; private set; }
        public static bool UseTransparency { get; private set; }
        public static bool SystemUsesLightTheme { get; private set; }
        public static Color SystemAccentColor { get; private set; }
        public static Color EffectiveAccentRingColor { get; private set; }

        // Frozen Fonts
        public static FontFamily DisplayFont { get; private set; }
        public static FontFamily TextFont { get; private set; }
        public static FontFamily IconFont { get; private set; }

        // Surface Brushes (Frozen)
        public static SolidColorBrush FlyoutBackdropBrush { get; private set; }
        public static SolidColorBrush FlyoutOpaqueBrush { get; private set; }
        public static SolidColorBrush CardBrush { get; private set; }
        public static SolidColorBrush CardHoverBrush { get; private set; }
        public static SolidColorBrush CardPressedBrush { get; private set; }
        public static SolidColorBrush DrawerBrush { get; private set; }
        public static SolidColorBrush HeaderFooterBrush { get; private set; }
        public static SolidColorBrush BorderSubtleBrush { get; private set; }
        public static SolidColorBrush AccentRingBrush { get; private set; }

        // Typography Brushes
        public static SolidColorBrush TextPrimaryBrush { get; private set; }
        public static SolidColorBrush TextSecondaryBrush { get; private set; }
        public static SolidColorBrush TextMutedBrush { get; private set; }

        // Semantic Status Brushes
        public static SolidColorBrush StatusFocusBrush { get; private set; }
        public static SolidColorBrush StatusFocusFillBrush { get; private set; }
        public static SolidColorBrush StatusFocusBorderBrush { get; private set; }

        public static SolidColorBrush StatusECoreBrush { get; private set; }
        public static SolidColorBrush StatusECoreFillBrush { get; private set; }
        public static SolidColorBrush StatusECoreBorderBrush { get; private set; }

        public static SolidColorBrush StatusNormalBrush { get; private set; }
        public static SolidColorBrush StatusNormalFillBrush { get; private set; }
        public static SolidColorBrush StatusNormalBorderBrush { get; private set; }

        public static SolidColorBrush StatusTrimBrush { get; private set; }
        public static SolidColorBrush StatusTrimFillBrush { get; private set; }

        public static SolidColorBrush StatusWarningBrush { get; private set; }
        public static SolidColorBrush StatusWarningFillBrush { get; private set; }
        public static SolidColorBrush StatusWarningBorderBrush { get; private set; }

        public static SolidColorBrush PillNeutralFillBrush { get; private set; }
        public static SolidColorBrush PillNeutralHoverBrush { get; private set; }
        public static SolidColorBrush ToastBackgroundBrush { get; private set; }
        public static SolidColorBrush ToastBorderBrush { get; private set; }

        static ThemeTokens()
        {
            InitializeFonts();
            InitializeStaticBrushes();
            RefreshFromSystem();
        }

        private static void InitializeFonts()
        {
            // Direct fallback family list avoids enumerating all system fonts via DirectWrite (~40MB WS savings)
            DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
            TextFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
            IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol");
        }

        public static void TrimSelfWorkingSet()
        {
            try
            {
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }

        private static void InitializeStaticBrushes()
        {
            FlyoutBackdropBrush = Freeze(Color.FromArgb(0xBF, 0x12, 0x12, 0x16));
            FlyoutOpaqueBrush = Freeze(Color.FromArgb(0xFF, 0x14, 0x14, 0x18));
            CardBrush = Freeze(Color.FromArgb(0xB8, 0x1D, 0x1D, 0x23));
            CardHoverBrush = Freeze(Color.FromArgb(0xE6, 0x27, 0x27, 0x30));
            CardPressedBrush = Freeze(Color.FromArgb(0xFF, 0x30, 0x30, 0x3B));
            DrawerBrush = Freeze(Color.FromArgb(0xD9, 0x16, 0x16, 0x1C));
            HeaderFooterBrush = Freeze(Color.FromArgb(0x80, 0x18, 0x18, 0x1E));
            BorderSubtleBrush = Freeze(Color.FromArgb(0xFF, 0x2E, 0x2E, 0x38));

            TextPrimaryBrush = Freeze(Color.FromRgb(0xF4, 0xF4, 0xF8));
            TextSecondaryBrush = Freeze(Color.FromRgb(0xA4, 0xA4, 0xB2));
            TextMutedBrush = Freeze(Color.FromRgb(0x6F, 0x6F, 0x7E));

            StatusFocusBrush = Freeze(Color.FromRgb(0x34, 0xD3, 0x99));
            StatusFocusFillBrush = Freeze(Color.FromArgb(0x22, 0x34, 0xD3, 0x99));
            StatusFocusBorderBrush = Freeze(Color.FromArgb(0x55, 0x34, 0xD3, 0x99));

            StatusECoreBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
            StatusECoreFillBrush = Freeze(Color.FromArgb(0x1E, 0xFB, 0xBF, 0x24));
            StatusECoreBorderBrush = Freeze(Color.FromArgb(0x4D, 0xFB, 0xBF, 0x24));

            StatusNormalBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
            StatusNormalFillBrush = Freeze(Color.FromArgb(0x1E, 0x60, 0xA5, 0xFA));
            StatusNormalBorderBrush = Freeze(Color.FromArgb(0x4D, 0x60, 0xA5, 0xFA));

            StatusTrimBrush = Freeze(Color.FromRgb(0xA7, 0x8B, 0xFA));
            StatusTrimFillBrush = Freeze(Color.FromArgb(0x22, 0xA7, 0x8B, 0xFA));

            StatusWarningBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
            StatusWarningFillBrush = Freeze(Color.FromArgb(0x1E, 0xF8, 0x71, 0x71));
            StatusWarningBorderBrush = Freeze(Color.FromArgb(0x4D, 0xF8, 0x71, 0x71));

            PillNeutralFillBrush = Freeze(Color.FromArgb(0xFF, 0x24, 0x24, 0x2C));
            PillNeutralHoverBrush = Freeze(Color.FromArgb(0xFF, 0x30, 0x30, 0x3B));

            ToastBackgroundBrush = Freeze(Color.FromArgb(0xEB, 0x16, 0x16, 0x1A));
            ToastBorderBrush = Freeze(Color.FromArgb(0xFF, 0x32, 0x32, 0x3C));
        }

        public static void RefreshFromSystem()
        {
            bool transparency = true;
            bool lightSystem = false;
            Color accent = Color.FromRgb(0xBF, 0xBF, 0xBF);

            try
            {
                using (RegistryKey pers = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (pers != null)
                    {
                        object et = pers.GetValue("EnableTransparency");
                        if (et is int) transparency = ((int)et) != 0;

                        object slt = pers.GetValue("SystemUsesLightTheme");
                        if (slt is int) lightSystem = ((int)slt) != 0;
                    }
                }
            }
            catch { }

            try
            {
                using (RegistryKey dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (dwm != null)
                    {
                        object ac = dwm.GetValue("AccentColor");
                        if (ac is int)
                        {
                            uint abgr = unchecked((uint)(int)ac);
                            byte r = (byte)(abgr & 0xFF);
                            byte g = (byte)((abgr >> 8) & 0xFF);
                            byte b = (byte)((abgr >> 16) & 0xFF);
                            accent = Color.FromRgb(r, g, b);
                        }
                    }
                }
            }
            catch { }

            IsWindows11 = Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= 22000;
            UseTransparency = IsWindows11 && transparency && !SystemParameters.HighContrast;
            SystemUsesLightTheme = lightSystem;
            SystemAccentColor = accent;

            // If user accent is monochrome/neutral (like #BFBFBF), fall back to crisp #D4D4DC for rings
            double sat = ComputeSaturation(accent);
            EffectiveAccentRingColor = sat >= 0.20 ? accent : Color.FromRgb(0xD4, 0xD4, 0xDC);
            AccentRingBrush = Freeze(EffectiveAccentRingColor);
        }

        public static SolidColorBrush GetActiveFlyoutSurfaceBrush()
        {
            return UseTransparency ? FlyoutBackdropBrush : FlyoutOpaqueBrush;
        }

        public static void ApplyDwmFlyoutChrome(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;

            try
            {
                var margins = new MARGINS
                {
                    cxLeftWidth = -1,
                    cxRightWidth = -1,
                    cyTopHeight = -1,
                    cyBottomHeight = -1
                };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);

                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                // Win11-only corner rounding, custom border color, and Acrylic backdrop
                if (IsWindows11)
                {
                    int corner = DWMWCP_ROUND;
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

                    // BGR for #2E2E38 -> 0x00382E2E
                    int borderColorBgr = 0x00382E2E;
                    DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColorBgr, sizeof(int));

                    int backdrop = UseTransparency ? DWMSBT_TRANSIENTWINDOW : DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                }
            }
            catch
            {
                // Graceful fallback on older DWM/virtualized drivers
            }
        }

        private static double ComputeSaturation(Color c)
        {
            double r = c.R / 255.0;
            double g = c.G / 255.0;
            double b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            if (max <= 0.0001) return 0.0;
            return (max - min) / max;
        }

        private static SolidColorBrush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
