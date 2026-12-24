using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FocusTray.Contracts;

namespace FocusTray.UI
{
    internal sealed class HudToastWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        private const int SW_HIDE = 0;
        private const int SW_SHOWNOACTIVATE = 4;
        private const uint MONITOR_DEFAULTTONEAREST = 2u;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001u;
        private const uint SWP_NOMOVE = 0x0002u;
        private const uint SWP_NOZORDER = 0x0004u;
        private const uint SWP_NOACTIVATE = 0x0010u;
        private const uint SWP_FRAMECHANGED = 0x0020u;
        private const uint SWP_SHOWWINDOW = 0x0040u;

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
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private readonly Border _rootCard;
        private readonly TranslateTransform _rootTranslate;
        private readonly Border _accentBar;
        private readonly TextBlock _iconGlyph;
        private readonly TextBlock _titleText;
        private readonly TextBlock _subtitleText;
        private readonly DispatcherTimer _hideTimer;

        private IntPtr _hwnd;
        private bool _isVisible;

        public HudToastWindow()
        {
            Width = 320;
            Height = 72;
            AllowsTransparency = true;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            Background = Brushes.Transparent;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            _rootTranslate = new TranslateTransform(0, 0);
            _rootCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ThemeTokens.ToastBackgroundBrush,
                BorderBrush = ThemeTokens.ToastBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 14, 10),
                RenderTransform = _rootTranslate,
                Opacity = 0
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _accentBar = new Border
            {
                Width = 4,
                CornerRadius = new CornerRadius(2),
                Background = ThemeTokens.StatusFocusBrush,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 2, 0, 2)
            };
            Grid.SetColumn(_accentBar, 0);

            _iconGlyph = new TextBlock
            {
                FontFamily = ThemeTokens.IconFont,
                FontSize = 16,
                Foreground = ThemeTokens.StatusFocusBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Text = "\uE768"
            };
            Grid.SetColumn(_iconGlyph, 2);

            var textStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };

            _titleText = new TextBlock
            {
                FontFamily = ThemeTokens.TextFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            TextOptions.SetTextFormattingMode(_titleText, TextFormattingMode.Display);

            _subtitleText = new TextBlock
            {
                FontFamily = ThemeTokens.TextFont,
                FontSize = 12,
                Foreground = ThemeTokens.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            TextOptions.SetTextFormattingMode(_subtitleText, TextFormattingMode.Display);

            textStack.Children.Add(_titleText);
            textStack.Children.Add(_subtitleText);
            Grid.SetColumn(textStack, 4);

            grid.Children.Add(_accentBar);
            grid.Children.Add(_iconGlyph);
            grid.Children.Add(textStack);
            _rootCard.Child = grid;
            Content = _rootCard;

            _hideTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(2200)
            };
            _hideTimer.Tick += OnHideTimerTick;

            SourceInitialized += OnSourceInitialized;
        }

        private bool _prewarmed;

        public void Prewarm()
        {
            if (_prewarmed) return;
            _prewarmed = true;
            ShowActivated = false;
            Left = -32000;
            Top = -32000;
            // Connect WPF RootVisual / UpdateLayeredWindow pipeline once, then hide strictly via Win32 SW_HIDE
            Show();
            UpdateLayout();
            if (_hwnd != IntPtr.Zero)
            {
                ShowWindow(_hwnd, SW_HIDE);
            }
        }

        public void ShowToast(HudToastPayload payload)
        {
            if (payload == null) return;
            if (!_prewarmed || _hwnd == IntPtr.Zero)
            {
                Prewarm();
            }

            _hideTimer.Stop();

            Brush toneBrush;
            string glyph;
            switch (payload.Tone)
            {
                case ToastTone.FocusOn:
                    toneBrush = ThemeTokens.StatusFocusBrush;
                    glyph = "\uE73E";
                    break;
                case ToastTone.Warning:
                    toneBrush = ThemeTokens.StatusWarningBrush;
                    glyph = "\uE7BA";
                    break;
                default:
                    toneBrush = ThemeTokens.StatusNormalBrush;
                    glyph = "\uE777";
                    break;
            }

            _accentBar.Background = toneBrush;
            _iconGlyph.Foreground = toneBrush;
            _iconGlyph.Text = glyph;
            _titleText.Text = payload.Title ?? string.Empty;
            _subtitleText.Text = payload.Subtitle ?? string.Empty;

            PositionOnActiveMonitor();
            UpdateLayout();

            if (!_isVisible)
            {
                _isVisible = true;
                ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            AnimateIn();
            _hideTimer.Start();
        }

        private void PositionOnActiveMonitor()
        {
            IntPtr fg = GetForegroundWindow();
            IntPtr hMon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfoW(hMon, ref mi))
            {
                Left = SystemParameters.WorkArea.Right - Width - 16;
                Top = SystemParameters.WorkArea.Bottom - Height - 16;
                return;
            }

            double scale = GetScaleForWindow(_hwnd);
            double workRightDip = mi.rcWork.right / scale;
            double workBottomDip = mi.rcWork.bottom / scale;
            double workLeftDip = mi.rcWork.left / scale;
            double workTopDip = mi.rcWork.top / scale;

            Left = Math.Max(workLeftDip + 16, workRightDip - Width - 16);
            Top = Math.Max(workTopDip + 16, workBottomDip - Height - 16);
        }

        private static double GetScaleForWindow(IntPtr hwnd)
        {
            try
            {
                uint dpi = hwnd != IntPtr.Zero ? GetDpiForWindow(hwnd) : 96u;
                return dpi > 0 ? dpi / 96.0 : 1.0;
            }
            catch
            {
                return 1.0;
            }
        }

        private void AnimateIn()
        {
            _rootCard.BeginAnimation(OpacityProperty, null);
            _rootTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            if (!SystemParameters.ClientAreaAnimation)
            {
                _rootCard.Opacity = 1.0;
                _rootTranslate.Y = 0;
                return;
            }

            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var slide = new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            _rootCard.BeginAnimation(OpacityProperty, fade);
            _rootTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private void OnHideTimerTick(object sender, EventArgs e)
        {
            _hideTimer.Stop();

            if (!SystemParameters.ClientAreaAnimation)
            {
                _isVisible = false;
                if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, SW_HIDE);
                return;
            }

            var fadeOut = new DoubleAnimation(_rootCard.Opacity, 0.0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fadeOut.Completed += (s2, e2) =>
            {
                if (!_hideTimer.IsEnabled)
                {
                    _isVisible = false;
                    if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, SW_HIDE);
                }
            };
            _rootCard.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyNoActivateStyles(_hwnd);
            var src = HwndSource.FromHwnd(_hwnd);
            if (src != null)
            {
                src.AddHook(WndProc);
            }
        }

        private static void ApplyNoActivateStyles(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex |= (long)(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_TRANSPARENT);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }
    }
}
