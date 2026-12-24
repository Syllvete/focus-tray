using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using FocusTray.Contracts;

namespace FocusTray.UI
{
    internal sealed class TrayIconHost : IDisposable
    {
        private const int ENGINE_HOTKEY_ID = 0x4654; // Matches FocusEngine.HotkeyId ('FT')
        private const uint MOD_NOREPEAT = 0x4000u;

        private const int WM_USER = 0x0400;
        private const int WM_APP = 0x8000;
        private const int WM_TRAYICON = WM_APP + 1;
        private const int WM_QUERYENDSESSION = 0x0011;
        private const int WM_ENDSESSION = 0x0016;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        private const int WM_HOTKEY = 0x0312;
        private const int WM_CONTEXTMENU = 0x007B;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;
        private const int NIN_SELECT = WM_USER + 0;
        private const int NIN_KEYSELECT = WM_USER + 1;

        private const uint NIM_ADD = 0x00000000u;
        private const uint NIM_MODIFY = 0x00000001u;
        private const uint NIM_DELETE = 0x00000002u;
        private const uint NIM_SETVERSION = 0x00000004u;
        private const uint NOTIFYICON_VERSION_4 = 4u;

        private const uint NIF_MESSAGE = 0x00000001u;
        private const uint NIF_ICON = 0x00000002u;
        private const uint NIF_TIP = 0x00000004u;
        private const uint NIF_SHOWTIP = 0x00000080u;

        private const uint TRAY_ICON_ID = 1001u;
        private const int SM_CXSMICON = 49;
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        public const string WakeupMessageName = "FocusTray_Wakeup_v1";

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NOTIFYICONIDENTIFIER
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public Guid guidItem;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private readonly HwndSource _hwndSource;
        private readonly uint _wmTaskbarCreated;
        private readonly uint _wmWakeup;

        private IntPtr _currentIconHandle = IntPtr.Zero;
        private TraySummaryDto _latestSummary;
        private uint _suspendedMods;
        private uint _suspendedVk;
        private bool _suspendedForCapture;
        private int _lastFlyoutDeactivatedTick;
        private bool _disposed;

        private ContextMenu _darkContextMenu;

        public IntPtr Hwnd { get { return _hwndSource.Handle; } }

        public event Action HotkeyPressed;
        public event Action TrayLeftClicked;
        public event Action OpenFlyoutRequested;
        public event Action OpenSettingsRequested;
        public event Action ToggleHeroRequested;
        public event Action WakeupRequested;
        public event Action ThemeChanged;
        public event Action SessionEndingRequested;
        public event Action ExitRequested;

        public TrayIconHost()
        {
            _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _wmWakeup = RegisterWindowMessageW(WakeupMessageName);

            var p = new HwndSourceParameters("FocusTray_MessageHost")
            {
                Width = 0,
                Height = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = WS_POPUP,
                ExtendedWindowStyle = WS_EX_TOOLWINDOW
            };

            _hwndSource = new HwndSource(p);
            _hwndSource.AddHook(WndProc);

            _latestSummary = new TraySummaryDto(false, string.Empty, 0, "Ctrl+Alt+F", true);
            AddOrUpdateTrayIcon(add: true);
        }

        public void NotifyFlyoutDeactivated()
        {
            _lastFlyoutDeactivatedTick = Environment.TickCount;
        }

        public void UpdateStatus(TraySummaryDto summary)
        {
            if (_disposed || summary == null) return;
            _latestSummary = summary;
            AddOrUpdateTrayIcon(add: false);
        }

        public bool TryGetIconRect(out RECT rect)
        {
            var id = new NOTIFYICONIDENTIFIER
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)),
                hWnd = _hwndSource.Handle,
                uID = TRAY_ICON_ID,
                guidItem = Guid.Empty
            };
            return Shell_NotifyIconGetRect(ref id, out rect) == 0;
        }

        public void SuspendEngineHotkeyForCapture(uint currentMods, uint currentVk)
        {
            if (_disposed || _suspendedForCapture) return;
            _suspendedMods = currentMods & 0x000Fu;
            _suspendedVk = currentVk;
            UnregisterHotKey(_hwndSource.Handle, ENGINE_HOTKEY_ID);
            _suspendedForCapture = true;
        }

        public void ResumeEngineHotkeyAfterCapture()
        {
            if (_disposed || !_suspendedForCapture) return;
            _suspendedForCapture = false;
            if (_suspendedVk != 0)
            {
                RegisterHotKey(_hwndSource.Handle, ENGINE_HOTKEY_ID, _suspendedMods | MOD_NOREPEAT, _suspendedVk);
            }
        }

        private void AddOrUpdateTrayIcon(bool add)
        {
            IntPtr newIcon = RenderTrayIconHandle(_latestSummary != null && _latestSummary.IsFocusActive);
            IntPtr oldIcon = _currentIconHandle;
            _currentIconHandle = newIcon;

            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATAW)),
                hWnd = _hwndSource.Handle,
                uID = TRAY_ICON_ID,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
                uCallbackMessage = WM_TRAYICON,
                hIcon = newIcon,
                szTip = BuildTooltip(_latestSummary),
                uTimeoutOrVersion = NOTIFYICON_VERSION_4
            };

            if (add)
            {
                Shell_NotifyIconW(NIM_ADD, ref nid);
                Shell_NotifyIconW(NIM_SETVERSION, ref nid);
            }
            else
            {
                if (!Shell_NotifyIconW(NIM_MODIFY, ref nid))
                {
                    Shell_NotifyIconW(NIM_ADD, ref nid);
                    Shell_NotifyIconW(NIM_SETVERSION, ref nid);
                }
            }

            if (oldIcon != IntPtr.Zero && oldIcon != newIcon)
            {
                DestroyIcon(oldIcon);
            }
        }

        private static string BuildTooltip(TraySummaryDto summary)
        {
            if (summary == null)
            {
                return "Focus Tray — Ready";
            }

            string tip;
            if (summary.IsFocusActive)
            {
                string app = Truncate(string.IsNullOrWhiteSpace(summary.FocusedDisplayName) ? "Active App" : summary.FocusedDisplayName, 36);
                string corePhrase = summary.IsHybridCpu ? "efficiency cores" : "low priority";
                tip = "Focus Tray — Focusing: " + app + "\n" + summary.ParkedAppCount + " apps on " + corePhrase;
            }
            else
            {
                string hotkey = string.IsNullOrWhiteSpace(summary.HotkeyLabel) ? "Ctrl+Alt+F" : summary.HotkeyLabel;
                tip = "Focus Tray — Ready\nPress " + hotkey + " to focus active app";
            }

            return Truncate(tip, 120);
        }

        private static string Truncate(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text ?? string.Empty;
            return text.Substring(0, maxLen - 1) + "…";
        }

        private static IntPtr RenderTrayIconHandle(bool isActive)
        {
            int size = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.Clear(System.Drawing.Color.Transparent);

                    float pad = size * 0.14f;
                    float boxSize = size - pad * 2f;
                    float radius = size * 0.24f;
                    float strokeWidth = Math.Max(1.6f, size * 0.11f);

                    System.Drawing.Color ringColor;
                    System.Drawing.Color coreColor;
                    if (isActive)
                    {
                        ringColor = System.Drawing.Color.FromArgb(255, 0x34, 0xD3, 0x99);
                        coreColor = System.Drawing.Color.FromArgb(255, 0x34, 0xD3, 0x99);
                    }
                    else
                    {
                        ringColor = ThemeTokens.SystemUsesLightTheme
                            ? System.Drawing.Color.FromArgb(255, 0x1F, 0x1F, 0x26)
                            : System.Drawing.Color.FromArgb(255, 0xE6, 0xE6, 0xEE);
                        coreColor = System.Drawing.Color.FromArgb(255, 0x60, 0xA5, 0xFA);
                    }

                    using (var path = CreateRoundedRect(pad, pad, boxSize, boxSize, radius))
                    using (var pen = new System.Drawing.Pen(ringColor, strokeWidth))
                    {
                        g.DrawPath(pen, path);
                    }

                    float dotRadius = isActive ? size * 0.21f : size * 0.16f;
                    float center = size * 0.5f;
                    using (var brush = new SolidBrush(coreColor))
                    {
                        g.FillEllipse(brush, center - dotRadius, center - dotRadius, dotRadius * 2f, dotRadius * 2f);
                    }
                }

                return bmp.GetHicon();
            }
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            float d = r * 2f;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void ShowDarkContextMenu()
        {
            SetForegroundWindow(_hwndSource.Handle);

            var menu = new ContextMenu
            {
                Background = ThemeTokens.FlyoutOpaqueBrush,
                Foreground = ThemeTokens.TextPrimaryBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                FontFamily = ThemeTokens.TextFont,
                FontSize = 13,
                Padding = new Thickness(4),
                HasDropShadow = true
            };
            menu.Template = BuildDarkContextMenuTemplate();

            bool active = _latestSummary != null && _latestSummary.IsFocusActive;
            string heroText = active ? "Restore Normal" : "Focus Active App";

            menu.Items.Add(BuildMenuItem(heroText, () =>
            {
                var h = ToggleHeroRequested;
                if (h != null) h();
            }));
            menu.Items.Add(BuildMenuItem("Open Focus Tray", () =>
            {
                var h = OpenFlyoutRequested;
                if (h != null) h();
            }));
            menu.Items.Add(BuildMenuItem("Settings", () =>
            {
                var h = OpenSettingsRequested;
                if (h != null) h();
            }));

            var sep = new Separator
            {
                Background = ThemeTokens.BorderSubtleBrush,
                Height = 1,
                Margin = new Thickness(8, 4, 8, 4)
            };
            sep.Template = BuildSeparatorTemplate();
            menu.Items.Add(sep);

            menu.Items.Add(BuildMenuItem("Quit Focus Tray", () =>
            {
                var h = ExitRequested;
                if (h != null) h();
            }));

            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            _darkContextMenu = menu;
        }

        private static MenuItem BuildMenuItem(string header, Action onClick)
        {
            var item = new MenuItem
            {
                Header = header,
                Foreground = ThemeTokens.TextPrimaryBrush,
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new Thickness(12, 7, 16, 7),
                MinHeight = 32,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            item.Template = BuildDarkMenuItemTemplate();
            item.Click += (s, e) => onClick();
            return item;
        }

        private static ControlTemplate BuildDarkContextMenuTemplate()
        {
            var template = new ControlTemplate(typeof(ContextMenu));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.BackgroundProperty, ThemeTokens.FlyoutOpaqueBrush);
            border.SetValue(Border.BorderBrushProperty, ThemeTokens.BorderSubtleBrush);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.PaddingProperty, new Thickness(4));

            var stack = new FrameworkElementFactory(typeof(StackPanel));
            stack.SetValue(StackPanel.IsItemsHostProperty, true);
            border.AppendChild(stack);
            template.VisualTree = border;
            return template;
        }

        private static ControlTemplate BuildDarkMenuItemTemplate()
        {
            var template = new ControlTemplate(typeof(MenuItem));
            var border = new FrameworkElementFactory(typeof(Border), "ItemBd");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            border.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
            border.SetValue(Border.PaddingProperty, new Thickness(10, 6, 14, 6));

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, ThemeTokens.CardHoverBrush, "ItemBd"));

            template.VisualTree = border;
            template.Triggers.Add(hoverTrigger);
            return template;
        }

        private static ControlTemplate BuildSeparatorTemplate()
        {
            var template = new ControlTemplate(typeof(Separator));
            var rect = new FrameworkElementFactory(typeof(Border));
            rect.SetValue(Border.HeightProperty, 1.0);
            rect.SetValue(Border.BackgroundProperty, ThemeTokens.BorderSubtleBrush);
            rect.SetValue(Border.MarginProperty, new Thickness(6, 3, 6, 3));
            template.VisualTree = rect;
            return template;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == ENGINE_HOTKEY_ID)
            {
                handled = true;
                if (!_suspendedForCapture)
                {
                    var h = HotkeyPressed;
                    if (h != null) h();
                }
                return IntPtr.Zero;
            }

            if (msg == WM_TRAYICON)
            {
                int evt = lParam.ToInt32() & 0xFFFF;
                if (evt == WM_LBUTTONUP || evt == NIN_SELECT || evt == NIN_KEYSELECT)
                {
                    handled = true;
                    int elapsed = unchecked(Environment.TickCount - _lastFlyoutDeactivatedTick);
                    if (elapsed >= 0 && elapsed < 200)
                    {
                        return IntPtr.Zero;
                    }

                    var h = TrayLeftClicked;
                    if (h != null) h();
                    return IntPtr.Zero;
                }
                if (evt == WM_RBUTTONUP || evt == WM_CONTEXTMENU)
                {
                    handled = true;
                    ShowDarkContextMenu();
                    return IntPtr.Zero;
                }
            }

            if (msg == _wmTaskbarCreated && _wmTaskbarCreated != 0)
            {
                AddOrUpdateTrayIcon(add: true);
                return IntPtr.Zero;
            }

            if (msg == _wmWakeup && _wmWakeup != 0)
            {
                handled = true;
                var h = WakeupRequested;
                if (h != null) h();
                return IntPtr.Zero;
            }

            if (msg == WM_SETTINGCHANGE || msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                ThemeTokens.RefreshFromSystem();
                AddOrUpdateTrayIcon(add: false);
                var h = ThemeChanged;
                if (h != null) h();
                return IntPtr.Zero;
            }

            if (msg == WM_QUERYENDSESSION || msg == WM_ENDSESSION)
            {
                var h = SessionEndingRequested;
                if (h != null) h();
                handled = true;
                return new IntPtr(1);
            }

            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_darkContextMenu != null)
            {
                _darkContextMenu.IsOpen = false;
            }

            var nid = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATAW)),
                hWnd = _hwndSource.Handle,
                uID = TRAY_ICON_ID
            };
            Shell_NotifyIconW(NIM_DELETE, ref nid);

            if (_currentIconHandle != IntPtr.Zero)
            {
                DestroyIcon(_currentIconHandle);
                _currentIconHandle = IntPtr.Zero;
            }

            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
        }
    }
}
