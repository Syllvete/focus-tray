using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using FocusTray.Contracts;

namespace FocusTray.UI
{
    internal sealed class FlyoutWindow : Window
    {
        private const double FlyoutWidth = 400.0;
        private const double ScreenMargin = 12.0;

        private readonly IFocusEngine _engine;
        private readonly TrayIconHost _trayHost;
        private readonly IconCache _iconCache;

        private readonly Border _rootSurface;
        private readonly TranslateTransform _rootTranslate;

        // Header
        private readonly Border _headerMarkRing;
        private readonly Border _headerMarkDot;
        private readonly Border _headerStatusPill;
        private readonly TextBlock _headerStatusText;
        private readonly Button _settingsBtn;

        // Body swapper
        private readonly Grid _mainView;
        private readonly Grid _settingsView;

        // Main view controls
        private readonly Border _heroBanner;
        private readonly TextBlock _heroTitle;
        private readonly TextBlock _heroSubtitle;
        private readonly Button _heroActionBtn;
        private readonly ScrollViewer _appScrollViewer;
        private readonly StackPanel _appListPanel;
        private readonly TextBlock _footerRamText;
        private readonly TextBlock _footerHotkeyText;

        // Settings view controls
        private readonly Border _hotkeyBox;
        private readonly TextBlock _hotkeyValueText;
        private readonly Button _hotkeyChangeBtn;
        private readonly TextBlock _hotkeyErrorText;
        private readonly StackPanel _settingsTogglesPanel;
        private readonly ScrollViewer _settingsScrollViewer;

        private EngineStateSnapshot _latestSnapshot;
        private string _expandedAppKey;
        private bool _backgroundExpanded;
        private bool _isSettingsOpen;
        private bool _isCapturingHotkey;
        private bool _isPrewarming;
        private int _selectedRowIndex = -1;

        private readonly List<AppGroupSnapshot> _visibleRowOrder = new List<AppGroupSnapshot>();
        private readonly List<Border> _visibleRowBorders = new List<Border>();
        private readonly Dictionary<string, string> _trimFeedbackByApp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private WorkAreaDip _workArea = new WorkAreaDip { Right = 1706.0, Bottom = 1042.0 };

        public event Action ExitRequested;

        public FlyoutWindow(IFocusEngine engine, TrayIconHost trayHost, IconCache iconCache)
        {
            _engine = engine;
            _trayHost = trayHost;
            _iconCache = iconCache;

            Width = FlyoutWidth;
            MinHeight = 240;
            MaxHeight = 560;
            SizeToContent = SizeToContent.Height;
            AllowsTransparency = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            Opacity = 1.0;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            // Red-Team U1 fix: zero resize border + no non-client frame edges so header icons have no deadzone
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                GlassFrameThickness = new Thickness(-1),
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(0),
                NonClientFrameEdges = NonClientFrameEdges.None
            });

            _rootTranslate = new TranslateTransform(0, 0);
            _rootSurface = new Border
            {
                Background = ThemeTokens.GetActiveFlyoutSurfaceBrush(),
                CornerRadius = new CornerRadius(12),
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                RenderTransform = _rootTranslate,
                Opacity = 1.0
            };

            var shell = new Grid();
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Dark slim 6-DIP scrollbar style for both App List and Settings ScrollViewers
            Resources.Add(typeof(ScrollBar), FlyoutStyles.BuildDarkScrollBarStyle());

            // Header
            var header = BuildHeader(out _headerMarkRing, out _headerMarkDot, out _headerStatusPill, out _headerStatusText, out _settingsBtn, out var closeBtn);
            closeBtn.Click += (s, e) => HideFlyout();
            Grid.SetRow(header, 0);
            shell.Children.Add(header);

            // Body host
            var bodyHost = new Grid();
            Grid.SetRow(bodyHost, 1);

            _mainView = BuildMainView(
                out _heroBanner,
                out _heroTitle,
                out _heroSubtitle,
                out _heroActionBtn,
                out _appScrollViewer,
                out _appListPanel,
                out _footerRamText,
                out _footerHotkeyText);

            _settingsView = BuildSettingsView(
                out _hotkeyBox,
                out _hotkeyValueText,
                out _hotkeyChangeBtn,
                out _hotkeyErrorText,
                out _settingsTogglesPanel,
                out _settingsScrollViewer);
            _settingsView.Visibility = Visibility.Collapsed;

            bodyHost.Children.Add(_mainView);
            bodyHost.Children.Add(_settingsView);
            shell.Children.Add(bodyHost);

            _rootSurface.Child = shell;
            Content = _rootSurface;

            SourceInitialized += OnSourceInitialized;
            SizeChanged += OnFlyoutSizeChanged;
            Deactivated += OnFlyoutDeactivated;
            PreviewKeyDown += OnFlyoutPreviewKeyDown;
        }

        public void Prewarm()
        {
            _isPrewarming = true;
            ShowActivated = false;
            Left = -32000;
            Top = -32000;
            Show();
            UpdateLayout();
            Hide();
            ShowActivated = true;
            _isPrewarming = false;
            ThemeTokens.TrimSelfWorkingSet();
        }

        public void ToggleAtAnchor(TrayIconHost.RECT? trayIconRect, bool openSettings = false)
        {
            if (IsVisible)
            {
                if (openSettings && !_isSettingsOpen)
                {
                    SetSettingsOpen(true);
                    Activate();
                    return;
                }
                HideFlyout();
                return;
            }

            ShowAtAnchor(trayIconRect, openSettings);
        }

        public void ShowAtAnchor(TrayIconHost.RECT? trayIconRect, bool openSettings = false)
        {
            RefreshThemeAppearance();
            SetSettingsOpen(openSettings);
            _selectedRowIndex = -1;

            if (_engine.CurrentSnapshot != null)
            {
                ApplySnapshot(_engine.CurrentSnapshot);
            }

            ComputeAnchorAndPosition(trayIconRect);

            ShowActivated = true;
            Opacity = 1.0;
            _engine.SetFlyoutVisible(true);
            _engine.RequestSnapshotRefreshAsync();

            Show();
            Activate();
            Focus();
            AnimateInnerOpen();
        }

        public void HideFlyout()
        {
            if (_isCapturingHotkey)
            {
                CancelHotkeyCapture();
            }

            _trimFeedbackByApp.Clear();
            _engine.SetFlyoutVisible(false);
            if (IsVisible)
            {
                Hide();
                ThemeTokens.TrimSelfWorkingSet();
            }
        }

        public void RefreshThemeAppearance()
        {
            _rootSurface.Background = ThemeTokens.GetActiveFlyoutSurfaceBrush();
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ThemeTokens.ApplyDwmFlyoutChrome(hwnd);
            }
        }

        public void ApplySnapshot(EngineStateSnapshot snapshot)
        {
            if (snapshot == null) return;
            _latestSnapshot = snapshot;

            if (_isSettingsOpen)
            {
                RebuildSettingsContent();
            }

            UpdateHeaderAndHero(snapshot);
            RebuildAppList(snapshot);
            UpdateFooter(snapshot);
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            var src = HwndSource.FromHwnd(hwnd);
            if (src != null && src.CompositionTarget != null)
            {
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
            }
            ThemeTokens.ApplyDwmFlyoutChrome(hwnd);
        }

        private void OnFlyoutSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_isPrewarming || !IsVisible) return;
            ReclampTopToWorkArea();
        }

        private void OnFlyoutDeactivated(object sender, EventArgs e)
        {
            if (_isPrewarming) return;
            _trayHost.NotifyFlyoutDeactivated();
            if (_isCapturingHotkey)
            {
                CancelHotkeyCapture();
            }
            HideFlyout();
        }

        private void ComputeAnchorAndPosition(TrayIconHost.RECT? trayIconRect)
        {
            double scaleX;
            _workArea = WindowAnchor.GetWorkAreaForAnchor(this, trayIconRect, out scaleX);

            double maxFlyoutHeight = Math.Max(260.0, Math.Min(560.0, (_workArea.Bottom - _workArea.Top) - ScreenMargin * 2));
            MaxHeight = maxFlyoutHeight;
            _appScrollViewer.MaxHeight = Math.Max(140.0, maxFlyoutHeight - 156.0);
            _settingsScrollViewer.MaxHeight = Math.Max(180.0, maxFlyoutHeight - 134.0);

            UpdateLayout();

            Left = WindowAnchor.ComputeHorizontalLeft(_workArea, trayIconRect, scaleX, FlyoutWidth, ScreenMargin);
            ReclampTopToWorkArea();
        }

        private void ReclampTopToWorkArea()
        {
            double height = ActualHeight > 0 ? ActualHeight : MinHeight;
            Top = WindowAnchor.ComputeVerticalTop(_workArea, height, ScreenMargin);
        }

        private void AnimateInnerOpen()
        {
            _rootSurface.BeginAnimation(OpacityProperty, null);
            _rootTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            if (!SystemParameters.ClientAreaAnimation)
            {
                _rootSurface.Opacity = 1.0;
                _rootTranslate.Y = 0;
                return;
            }

            var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var slide = new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            _rootSurface.BeginAnimation(OpacityProperty, fade);
            _rootTranslate.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private static UIElement BuildHeader(
            out Border markRing,
            out Border markDot,
            out Border statusPill,
            out TextBlock statusText,
            out Button settingsBtn,
            out Button closeBtn)
        {
            var bar = new Border
            {
                Height = 48,
                Padding = new Thickness(14, 0, 8, 0),
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            markDot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = ThemeTokens.StatusNormalBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            markRing = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5),
                BorderBrush = ThemeTokens.TextPrimaryBrush,
                BorderThickness = new Thickness(1.8),
                VerticalAlignment = VerticalAlignment.Center,
                Child = markDot
            };
            Grid.SetColumn(markRing, 0);

            var title = new TextBlock
            {
                Text = "Focus Tray",
                FontFamily = ThemeTokens.DisplayFont,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(title, TextFormattingMode.Display);
            Grid.SetColumn(title, 2);

            statusText = new TextBlock
            {
                Text = "Ready",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.StatusNormalBrush
            };
            TextOptions.SetTextFormattingMode(statusText, TextFormattingMode.Display);

            statusPill = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = ThemeTokens.StatusNormalFillBrush,
                BorderBrush = ThemeTokens.StatusNormalBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = statusText
            };
            Grid.SetColumn(statusPill, 4);

            settingsBtn = FlyoutStyles.CreateHeaderIconButton("\uE713", "Settings (Ctrl+,)", "Settings");
            Grid.SetColumn(settingsBtn, 5);

            closeBtn = FlyoutStyles.CreateHeaderIconButton("\uE8BB", "Close (Esc)", "Close");
            Grid.SetColumn(closeBtn, 7);

            grid.Children.Add(markRing);
            grid.Children.Add(title);
            grid.Children.Add(statusPill);
            grid.Children.Add(settingsBtn);
            grid.Children.Add(closeBtn);
            bar.Child = grid;
            return bar;
        }

        private Grid BuildMainView(
            out Border heroBanner,
            out TextBlock heroTitle,
            out TextBlock heroSubtitle,
            out Button heroActionBtn,
            out ScrollViewer scrollViewer,
            out StackPanel appListPanel,
            out TextBlock footerRam,
            out TextBlock footerHotkey)
        {
            var main = new Grid();
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Hero
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // List
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) }); // Footer

            // Hero banner
            heroBanner = new Border
            {
                Margin = new Thickness(12, 10, 12, 6),
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(10),
                Background = ThemeTokens.CardBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1)
            };

            var heroGrid = new Grid();
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var heroTextStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            heroTitle = new TextBlock
            {
                Text = "Ready to focus",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            TextOptions.SetTextFormattingMode(heroTitle, TextFormattingMode.Display);

            heroSubtitle = new TextBlock
            {
                Text = "Select an app below or press Ctrl+Alt+F",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11.5,
                Foreground = ThemeTokens.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            TextOptions.SetTextFormattingMode(heroSubtitle, TextFormattingMode.Display);

            heroTextStack.Children.Add(heroTitle);
            heroTextStack.Children.Add(heroSubtitle);
            Grid.SetColumn(heroTextStack, 0);

            heroActionBtn = FlyoutStyles.CreatePillButton("Focus App", ThemeTokens.StatusNormalFillBrush, ThemeTokens.StatusNormalBorderBrush, ThemeTokens.StatusNormalBrush);
            heroActionBtn.MinWidth = 96;
            heroActionBtn.Height = 36;
            heroActionBtn.Click += async (s, e) => await OnHeroActionClickedAsync();
            Grid.SetColumn(heroActionBtn, 2);

            heroGrid.Children.Add(heroTextStack);
            heroGrid.Children.Add(heroActionBtn);
            heroBanner.Child = heroGrid;
            Grid.SetRow(heroBanner, 0);
            main.Children.Add(heroBanner);

            // Scrollable app list
            appListPanel = new StackPanel
            {
                Margin = new Thickness(12, 2, 12, 8)
            };

            scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                CanContentScroll = false,
                Content = appListPanel
            };
            Grid.SetRow(scrollViewer, 1);
            main.Children.Add(scrollViewer);

            // Footer
            var footer = new Border
            {
                Height = 34,
                Padding = new Thickness(14, 0, 14, 0),
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(0, 1, 0, 0)
            };
            var footerGrid = new Grid();
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            footerRam = new TextBlock
            {
                Text = "RAM: --",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11.5,
                Foreground = ThemeTokens.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(footerRam, TextFormattingMode.Display);
            Grid.SetColumn(footerRam, 0);

            footerHotkey = new TextBlock
            {
                Text = "Hotkey: Ctrl+Alt+F",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11.5,
                Foreground = ThemeTokens.TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(footerHotkey, TextFormattingMode.Display);
            Grid.SetColumn(footerHotkey, 1);

            footerGrid.Children.Add(footerRam);
            footerGrid.Children.Add(footerHotkey);
            footer.Child = footerGrid;
            Grid.SetRow(footer, 2);
            main.Children.Add(footer);

            // Wire settings button click
            _settingsBtn.Click += (s, e) => SetSettingsOpen(!_isSettingsOpen);

            return main;
        }

        private Grid BuildSettingsView(
            out Border hotkeyBox,
            out TextBlock hotkeyValueText,
            out Button hotkeyChangeBtn,
            out TextBlock hotkeyErrorText,
            out StackPanel togglesPanel,
            out ScrollViewer settingsScrollViewer)
        {
            var settings = new Grid();
            settings.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            settings.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            settings.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });

            // Subheader
            var subHeader = new Border
            {
                Padding = new Thickness(10, 0, 14, 0),
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            var subGrid = new Grid();
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var backBtn = FlyoutStyles.CreateHeaderIconButton("\uE72B", "Back (Esc)", "Back");
            backBtn.Width = 34;
            backBtn.Height = 34;
            backBtn.Click += (s, e) => SetSettingsOpen(false);
            Grid.SetColumn(backBtn, 0);

            var subTitle = new TextBlock
            {
                Text = "Settings",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(subTitle, TextFormattingMode.Display);
            Grid.SetColumn(subTitle, 2);

            subGrid.Children.Add(backBtn);
            subGrid.Children.Add(subTitle);
            subHeader.Child = subGrid;
            Grid.SetRow(subHeader, 0);
            settings.Children.Add(subHeader);

            // Body scroll (compact margins so all 7 toggles fit inside 560 DIP without clipping)
            var bodyStack = new StackPanel
            {
                Margin = new Thickness(14, 8, 14, 6)
            };

            // Hotkey section
            var hkTitle = new TextBlock
            {
                Text = "GLOBAL HOTKEY",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextMutedBrush,
                Margin = new Thickness(2, 0, 0, 4)
            };
            bodyStack.Children.Add(hkTitle);

            hotkeyBox = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = ThemeTokens.CardBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 5, 8, 5),
                MinHeight = 40
            };

            var hkGrid = new Grid();
            hkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            hotkeyValueText = new TextBlock
            {
                Text = "Ctrl+Alt+F",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(hotkeyValueText, 0);

            hotkeyChangeBtn = FlyoutStyles.CreatePillButton("Change", ThemeTokens.PillNeutralFillBrush, ThemeTokens.BorderSubtleBrush, ThemeTokens.TextPrimaryBrush);
            hotkeyChangeBtn.Height = 30;
            hotkeyChangeBtn.MinWidth = 72;
            hotkeyChangeBtn.Click += (s, e) => BeginHotkeyCapture();
            Grid.SetColumn(hotkeyChangeBtn, 1);

            hkGrid.Children.Add(hotkeyValueText);
            hkGrid.Children.Add(hotkeyChangeBtn);
            hotkeyBox.Child = hkGrid;
            bodyStack.Children.Add(hotkeyBox);

            hotkeyErrorText = new TextBlock
            {
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11,
                Foreground = ThemeTokens.StatusWarningBrush,
                Margin = new Thickness(2, 3, 2, 1),
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap
            };
            bodyStack.Children.Add(hotkeyErrorText);

            var behavTitle = new TextBlock
            {
                Text = "BEHAVIOR",
                FontFamily = ThemeTokens.TextFont,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextMutedBrush,
                Margin = new Thickness(2, 8, 0, 2)
            };
            bodyStack.Children.Add(behavTitle);

            togglesPanel = new StackPanel();
            bodyStack.Children.Add(togglesPanel);

            settingsScrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                PanningMode = PanningMode.VerticalOnly,
                MaxHeight = 426,
                Content = bodyStack
            };
            Grid.SetRow(settingsScrollViewer, 1);
            settings.Children.Add(settingsScrollViewer);

            // Quit footer
            var quitBar = new Border
            {
                Padding = new Thickness(14, 6, 14, 8),
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(0, 1, 0, 0)
            };
            var quitBtn = FlyoutStyles.CreatePillButton("Quit Focus Tray", ThemeTokens.StatusWarningFillBrush, ThemeTokens.StatusWarningBorderBrush, ThemeTokens.StatusWarningBrush);
            quitBtn.Height = 34;
            quitBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            quitBtn.Click += (s, e) =>
            {
                var h = ExitRequested;
                if (h != null) h();
            };
            quitBar.Child = quitBtn;
            Grid.SetRow(quitBar, 2);
            settings.Children.Add(quitBar);

            return settings;
        }

        private void SetSettingsOpen(bool open)
        {
            if (_isCapturingHotkey && !open)
            {
                CancelHotkeyCapture();
            }

            _isSettingsOpen = open;
            _mainView.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            _settingsView.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _settingsBtn.Background = open ? ThemeTokens.CardHoverBrush : Brushes.Transparent;

            if (open)
            {
                RebuildSettingsContent();
            }
        }

        private void RebuildSettingsContent()
        {
            EngineStateSnapshot snap = _latestSnapshot ?? _engine.CurrentSnapshot;
            if (snap == null || snap.Settings == null) return;

            UserSettingsDto s = snap.Settings;
            if (!_isCapturingHotkey)
            {
                _hotkeyValueText.Text = UserSettingsDto.FormatHotkeyLabel(s.HotkeyModifiers, s.HotkeyVirtualKey);
                _hotkeyValueText.Foreground = ThemeTokens.TextPrimaryBrush;
                _hotkeyChangeBtn.Content = "Change";
            }

            bool isHybrid = snap.Topology != null && snap.Topology.IsHybridCpu;

            _settingsTogglesPanel.Children.Clear();
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Auto-catch new background tabs & child apps",
                s.AutoCatchChildren,
                val => MutateAndSaveSettings(dto => dto.AutoCatchChildren = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Free up RAM when focusing",
                s.TrimOnFocus,
                val => MutateAndSaveSettings(dto => dto.TrimOnFocus = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Protect audio & voice apps",
                s.ProtectAudio,
                val => MutateAndSaveSettings(dto => dto.ProtectAudio = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                isHybrid ? "Gentle E-Core scheduling (CPU Sets)" : "Gentle background scheduling",
                s.UseSoftCpuSets,
                val => MutateAndSaveSettings(dto => dto.UseSoftCpuSets = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Restore normal if focused app exits",
                s.AutoRestoreOnFocusedExit,
                val => MutateAndSaveSettings(dto => dto.AutoRestoreOnFocusedExit = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Show corner notification on hotkey",
                s.ShowHudToast,
                val => MutateAndSaveSettings(dto => dto.ShowHudToast = val)));
            _settingsTogglesPanel.Children.Add(BuildToggleRow(
                "Start Focus Tray when signing in",
                s.StartWithWindows,
                val => MutateAndSaveSettings(dto => dto.StartWithWindows = val)));
        }

        private UIElement BuildToggleRow(string label, bool isChecked, Action<bool> onChanged)
        {
            var row = new Grid
            {
                MinHeight = 34,
                Margin = new Thickness(0, 1, 0, 1)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new TextBlock
            {
                Text = label,
                FontFamily = ThemeTokens.TextFont,
                FontSize = 12.5,
                Foreground = ThemeTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            TextOptions.SetTextFormattingMode(text, TextFormattingMode.Display);
            Grid.SetColumn(text, 0);

            var toggleBtn = CreateSwitchToggle(label, isChecked, onChanged);
            Grid.SetColumn(toggleBtn, 2);

            row.Children.Add(text);
            row.Children.Add(toggleBtn);
            return row;
        }

        private static Button CreateSwitchToggle(string accessibleName, bool isOn, Action<bool> onToggle)
        {
            bool state = isOn;
            var track = new Border
            {
                Width = 38,
                Height = 20,
                CornerRadius = new CornerRadius(10),
                Background = state ? ThemeTokens.StatusFocusFillBrush : ThemeTokens.PillNeutralFillBrush,
                BorderBrush = state ? ThemeTokens.StatusFocusBrush : ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(2)
            };
            var knob = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = state ? ThemeTokens.StatusFocusBrush : ThemeTokens.TextSecondaryBrush,
                HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            track.Child = knob;

            var btn = new Button
            {
                Content = track,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 6, 0, 6),
                MinWidth = 44,
                MinHeight = 32,
                Cursor = Cursors.Hand,
                Focusable = true
            };
            AutomationProperties.SetName(btn, accessibleName);
            btn.Template = FlyoutStyles.BuildFlatButtonTemplate();
            btn.Click += (s, e) =>
            {
                state = !state;
                track.Background = state ? ThemeTokens.StatusFocusFillBrush : ThemeTokens.PillNeutralFillBrush;
                track.BorderBrush = state ? ThemeTokens.StatusFocusBrush : ThemeTokens.BorderSubtleBrush;
                knob.Background = state ? ThemeTokens.StatusFocusBrush : ThemeTokens.TextSecondaryBrush;
                knob.HorizontalAlignment = state ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                onToggle(state);
            };
            return btn;
        }

        private async void MutateAndSaveSettings(Action<UserSettingsDto> mutator)
        {
            EngineStateSnapshot snap = _latestSnapshot ?? _engine.CurrentSnapshot;
            if (snap == null || snap.Settings == null) return;

            // Red-Team C2: Always clone all fields so hidden/peer toggles are never clobbered
            UserSettingsDto next = snap.Settings.Clone();
            mutator(next);
            await _engine.UpdateSettingsAsync(next);
        }

        private void BeginHotkeyCapture()
        {
            if (_isCapturingHotkey)
            {
                CancelHotkeyCapture();
                return;
            }

            EngineStateSnapshot snap = _latestSnapshot ?? _engine.CurrentSnapshot;
            uint curMods = snap != null && snap.Settings != null ? snap.Settings.HotkeyModifiers : (0x0002u | 0x0001u);
            uint curVk = snap != null && snap.Settings != null ? snap.Settings.HotkeyVirtualKey : 0x46u;

            _isCapturingHotkey = true;
            _trayHost.SuspendEngineHotkeyForCapture(curMods, curVk);
            _hotkeyErrorText.Visibility = Visibility.Collapsed;
            _hotkeyBox.BorderBrush = ThemeTokens.AccentRingBrush;
            _hotkeyValueText.Text = "Press shortcut... (Esc cancels)";
            _hotkeyValueText.Foreground = ThemeTokens.TextSecondaryBrush;
            _hotkeyChangeBtn.Content = "Cancel";
            Focus();
        }

        private void CancelHotkeyCapture()
        {
            _isCapturingHotkey = false;
            _trayHost.ResumeEngineHotkeyAfterCapture();
            _hotkeyBox.BorderBrush = ThemeTokens.BorderSubtleBrush;
            RebuildSettingsContent();
        }

        private async void CommitCapturedHotkey(uint mods, uint vk)
        {
            _isCapturingHotkey = false;
            _hotkeyBox.BorderBrush = ThemeTokens.BorderSubtleBrush;

            // Restore engine's registered hotkey first so UpdateSettingsAsync cleanly unregisters & swaps (or no-ops if unchanged)
            _trayHost.ResumeEngineHotkeyAfterCapture();

            EngineStateSnapshot snap = _latestSnapshot ?? _engine.CurrentSnapshot;
            UserSettingsDto next = snap != null && snap.Settings != null
                ? snap.Settings.Clone()
                : new UserSettingsDto();
            next.HotkeyModifiers = mods;
            next.HotkeyVirtualKey = vk;

            SettingsApplyResult result = await _engine.UpdateSettingsAsync(next);
            if (!result.Ok)
            {
                _hotkeyErrorText.Text = result.HotkeyError ?? "Could not register shortcut.";
                _hotkeyErrorText.Visibility = Visibility.Visible;
            }
            else
            {
                _hotkeyErrorText.Visibility = Visibility.Collapsed;
            }

            RebuildSettingsContent();
        }

        private void UpdateHeaderAndHero(EngineStateSnapshot snap)
        {
            bool isHybrid = snap.Topology != null && snap.Topology.IsHybridCpu;
            string corePhrase = isHybrid ? "efficiency cores" : "low priority";

            if (snap.IsFocusActive && snap.FocusedApp != null)
            {
                _headerMarkRing.BorderBrush = ThemeTokens.StatusFocusBrush;
                _headerMarkDot.Background = ThemeTokens.StatusFocusBrush;
                _headerStatusText.Text = "Focusing";
                _headerStatusText.Foreground = ThemeTokens.StatusFocusBrush;
                _headerStatusPill.Background = ThemeTokens.StatusFocusFillBrush;
                _headerStatusPill.BorderBrush = ThemeTokens.StatusFocusBorderBrush;

                _heroBanner.Background = ThemeTokens.StatusFocusFillBrush;
                _heroBanner.BorderBrush = ThemeTokens.StatusFocusBorderBrush;
                _heroTitle.Text = "Focusing: " + snap.FocusedApp.DisplayName;
                string audioNote = snap.AudioProtectedCount > 0 ? " â€¢ Audio safe" : string.Empty;
                _heroSubtitle.Text = snap.ParkedAppCount + " apps on " + corePhrase + audioNote;

                _heroActionBtn.Content = "Restore All";
                _heroActionBtn.IsEnabled = true;
                FlyoutStyles.SetPillColors(_heroActionBtn, ThemeTokens.StatusFocusFillBrush, ThemeTokens.StatusFocusBorderBrush, ThemeTokens.StatusFocusBrush);
            }
            else
            {
                _headerMarkRing.BorderBrush = ThemeTokens.TextPrimaryBrush;
                _headerMarkDot.Background = ThemeTokens.StatusNormalBrush;
                _headerStatusText.Text = "Ready";
                _headerStatusText.Foreground = ThemeTokens.StatusNormalBrush;
                _headerStatusPill.Background = ThemeTokens.StatusNormalFillBrush;
                _headerStatusPill.BorderBrush = ThemeTokens.StatusNormalBorderBrush;

                _heroBanner.Background = ThemeTokens.CardBrush;
                _heroBanner.BorderBrush = ThemeTokens.BorderSubtleBrush;

                ForegroundCandidateSnapshot cand = snap.ForegroundCandidate;
                if (cand != null && cand.CanFocus)
                {
                    _heroTitle.Text = "Ready: " + cand.DisplayName;
                    _heroSubtitle.Text = "Moves background apps to " + corePhrase;
                    _heroActionBtn.Content = "Focus App";
                    _heroActionBtn.IsEnabled = true;
                    FlyoutStyles.SetPillColors(_heroActionBtn, ThemeTokens.StatusNormalFillBrush, ThemeTokens.StatusNormalBorderBrush, ThemeTokens.StatusNormalBrush);
                }
                else
                {
                    _heroTitle.Text = "Select an app below";
                    _heroSubtitle.Text = cand != null && !string.IsNullOrWhiteSpace(cand.BlockReason)
                        ? cand.BlockReason
                        : "Tap Focus on any app row";
                    _heroActionBtn.Content = "Focus App";
                    _heroActionBtn.IsEnabled = false;
                    FlyoutStyles.SetPillColors(_heroActionBtn, ThemeTokens.PillNeutralFillBrush, ThemeTokens.BorderSubtleBrush, ThemeTokens.TextMutedBrush);
                }
            }
        }

        private async Task OnHeroActionClickedAsync()
        {
            EngineStateSnapshot snap = _latestSnapshot ?? _engine.CurrentSnapshot;
            if (snap == null) return;

            if (snap.IsFocusActive)
            {
                await _engine.RestoreAllAsync();
            }
            else
            {
                await _engine.FocusForegroundCandidateAsync();
            }
        }

        private void RebuildAppList(EngineStateSnapshot snap)
        {
            _appListPanel.Children.Clear();
            _visibleRowOrder.Clear();
            _visibleRowBorders.Clear();

            if (snap.AppGroups == null || snap.AppGroups.Count == 0)
            {
                _appListPanel.Children.Add(new TextBlock
                {
                    Text = "No user applications detected.",
                    FontFamily = ThemeTokens.TextFont,
                    FontSize = 12.5,
                    Foreground = ThemeTokens.TextMutedBrush,
                    Margin = new Thickness(6, 16, 6, 16),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                return;
            }

            var focused = new List<AppGroupSnapshot>();
            var active = new List<AppGroupSnapshot>();
            var background = new List<AppGroupSnapshot>();
            long bgTotalBytes = 0;

            for (int i = 0; i < snap.AppGroups.Count; i++)
            {
                AppGroupSnapshot g = snap.AppGroups[i];
                if (g.Category == AppCategory.Focused) focused.Add(g);
                else if (g.Category == AppCategory.ActiveWindow) active.Add(g);
                else
                {
                    background.Add(g);
                    bgTotalBytes += g.TotalWorkingSetBytes;
                }
            }

            bool isHybrid = snap.Topology != null && snap.Topology.IsHybridCpu;

            if (focused.Count > 0)
            {
                _appListPanel.Children.Add(FlyoutStyles.BuildSectionLabel("FOCUSED"));
                for (int i = 0; i < focused.Count; i++)
                {
                    AddAppRowEntry(focused[i], isHybrid);
                }
            }

            if (active.Count > 0)
            {
                _appListPanel.Children.Add(FlyoutStyles.BuildSectionLabel("ACTIVE APPS"));
                for (int i = 0; i < active.Count; i++)
                {
                    AddAppRowEntry(active[i], isHybrid);
                }
            }

            if (background.Count > 0)
            {
                string chevron = _backgroundExpanded ? "\uE70D" : "\uE76C";
                var bgHeaderBtn = new Button
                {
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    MinHeight = 40,
                    Padding = new Thickness(4, 6, 4, 6),
                    Margin = new Thickness(0, 6, 0, 2),
                    Cursor = Cursors.Hand
                };
                bgHeaderBtn.Template = FlyoutStyles.BuildFlatButtonTemplate();

                var bgHeaderContent = new StackPanel { Orientation = Orientation.Horizontal };
                bgHeaderContent.Children.Add(new TextBlock
                {
                    Text = chevron,
                    FontFamily = ThemeTokens.IconFont,
                    FontSize = 11,
                    Foreground = ThemeTokens.TextMutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                });
                string bgLabel = "BACKGROUND APPS (" + background.Count + ") â€¢ " + FlyoutStyles.FormatMemory(bgTotalBytes);
                bgHeaderContent.Children.Add(new TextBlock
                {
                    Text = bgLabel,
                    FontFamily = ThemeTokens.TextFont,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeTokens.TextMutedBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                bgHeaderBtn.Content = bgHeaderContent;
                AutomationProperties.SetName(bgHeaderBtn, "Background Apps (" + background.Count + "), " + FlyoutStyles.FormatMemory(bgTotalBytes));
                bgHeaderBtn.Click += (s, e) =>
                {
                    _backgroundExpanded = !_backgroundExpanded;
                    if (_latestSnapshot != null) RebuildAppList(_latestSnapshot);
                };
                _appListPanel.Children.Add(bgHeaderBtn);

                if (_backgroundExpanded)
                {
                    for (int i = 0; i < background.Count; i++)
                    {
                        AddAppRowEntry(background[i], isHybrid);
                    }
                }
            }

            if (_selectedRowIndex >= _visibleRowBorders.Count)
            {
                _selectedRowIndex = _visibleRowBorders.Count - 1;
            }
            UpdateKeyboardSelectionVisuals();
        }

        private void AddAppRowEntry(AppGroupSnapshot group, bool isHybrid)
        {
            int rowIndex = _visibleRowOrder.Count;
            _visibleRowOrder.Add(group);

            bool isExpanded = string.Equals(_expandedAppKey, group.AppKey, StringComparison.OrdinalIgnoreCase);

            var outerCard = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = ThemeTokens.CardBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 6)
            };
            _visibleRowBorders.Add(outerCard);

            var cardStack = new StackPanel();

            // Main 48 DIP row (Red-Team U3: zero top-level [Trim] clutter; row click toggles safe drawer; explicit [Focus] triggers focus)
            var rowGrid = new Grid
            {
                MinHeight = 48,
                Margin = new Thickness(10, 4, 8, 4)
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Icon
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name/Meta
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Mode Pill
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Focus Button

            // App Icon + status dot
            var iconHost = new Grid
            {
                Width = 26,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Center
            };
            var iconImage = new Image
            {
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform
            };
            RenderOptions.SetBitmapScalingMode(iconImage, BitmapScalingMode.HighQuality);
            iconImage.Source = _iconCache.GetOrLoad(group.ExePath, Dispatcher, loaded => iconImage.Source = loaded);

            var statusDot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                BorderBrush = ThemeTokens.FlyoutOpaqueBrush,
                BorderThickness = new Thickness(1.2),
                Background = FlyoutStyles.GetRuntimeBrush(group.RuntimeState),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            iconHost.Children.Add(iconImage);
            iconHost.Children.Add(statusDot);
            Grid.SetColumn(iconHost, 0);

            // Name & Metadata (clickable safe zone -> expands inline drawer)
            var infoButton = new Button
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, 4, 4, 4),
                Cursor = Cursors.Hand,
                Focusable = false
            };
            infoButton.Template = FlyoutStyles.BuildFlatButtonTemplate();

            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string titleStr = group.ProcessCount > 1
                ? group.DisplayName + " (" + group.ProcessCount + ")"
                : group.DisplayName;
            var nameText = new TextBlock
            {
                Text = titleStr,
                FontFamily = ThemeTokens.TextFont,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            TextOptions.SetTextFormattingMode(nameText, TextFormattingMode.Display);

            string trimNotice;
            string metaStr = FlyoutStyles.FormatMemory(group.TotalWorkingSetBytes) + " â€¢ " + FlyoutStyles.FormatRuntimeLabel(group, isHybrid);
            if (_trimFeedbackByApp.TryGetValue(group.AppKey, out trimNotice) && !string.IsNullOrEmpty(trimNotice))
            {
                metaStr = metaStr + " â€¢ " + trimNotice;
            }
            var metaText = new TextBlock
            {
                Text = metaStr,
                FontFamily = ThemeTokens.TextFont,
                FontSize = 11.5,
                Foreground = !string.IsNullOrEmpty(trimNotice) ? ThemeTokens.StatusTrimBrush : ThemeTokens.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 1, 0, 0)
            };
            TextOptions.SetTextFormattingMode(metaText, TextFormattingMode.Display);

            infoStack.Children.Add(nameText);
            infoStack.Children.Add(metaText);
            infoButton.Content = infoStack;
            AutomationProperties.SetName(infoButton, titleStr + ", " + metaStr);
            infoButton.Click += (s, e) => ToggleRowDrawer(group.AppKey, rowIndex);
            Grid.SetColumn(infoButton, 2);

            // Mode Pill (toggles inline drawer)
            string pillLabel = FlyoutStyles.FormatPolicyPill(group);
            Brush pillFg = FlyoutStyles.GetRuntimeBrush(group.RuntimeState);
            var modeBtn = FlyoutStyles.CreatePillButton(
                pillLabel,
                ThemeTokens.PillNeutralFillBrush,
                ThemeTokens.BorderSubtleBrush,
                pillFg);
            modeBtn.Height = 32;
            modeBtn.Padding = new Thickness(8, 0, 8, 0);
            modeBtn.FontSize = 11.5;
            modeBtn.Click += (s, e) => ToggleRowDrawer(group.AppKey, rowIndex);
            Grid.SetColumn(modeBtn, 4);

            // Explicit [Focus] button or Focused indicator
            UIElement rightAction;
            if (group.RuntimeState == AppRuntimeState.Focused)
            {
                rightAction = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = ThemeTokens.StatusFocusFillBrush,
                    BorderBrush = ThemeTokens.StatusFocusBorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 0, 10, 0),
                    Height = 34,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = "Focused",
                        FontFamily = ThemeTokens.TextFont,
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeTokens.StatusFocusBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
            }
            else if (group.CanFocus)
            {
                var focusBtn = FlyoutStyles.CreatePillButton(
                    "Focus",
                    ThemeTokens.StatusNormalFillBrush,
                    ThemeTokens.StatusNormalBorderBrush,
                    ThemeTokens.StatusNormalBrush);
                focusBtn.MinWidth = 58;
                focusBtn.Height = 34;
                focusBtn.Click += async (s, e) => await _engine.FocusAppAsync(group.AppKey);
                rightAction = focusBtn;
            }
            else
            {
                rightAction = new Border { Width = 0 };
            }
            Grid.SetColumn(rightAction, 6);

            rowGrid.Children.Add(iconHost);
            rowGrid.Children.Add(infoButton);
            rowGrid.Children.Add(modeBtn);
            rowGrid.Children.Add(rightAction);
            cardStack.Children.Add(rowGrid);

            if (isExpanded)
            {
                cardStack.Children.Add(BuildInlineDrawer(group, isHybrid));
            }

            outerCard.Child = cardStack;
            outerCard.MouseEnter += (s, e) =>
            {
                if (_selectedRowIndex != rowIndex) outerCard.Background = ThemeTokens.CardHoverBrush;
            };
            outerCard.MouseLeave += (s, e) =>
            {
                outerCard.Background = ThemeTokens.CardBrush;
            };

            _appListPanel.Children.Add(outerCard);
        }

        private UIElement BuildInlineDrawer(AppGroupSnapshot group, bool isHybrid)
        {
            var drawer = new Border
            {
                MinHeight = 42,
                Background = ThemeTokens.DrawerBrush,
                BorderBrush = ThemeTokens.BorderSubtleBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(0, 0, 8, 8),
                Padding = new Thickness(8, 6, 8, 6)
            };

            if (!group.CanModifyThrottle)
            {
                string msg = group.RuntimeState == AppRuntimeState.Focused
                    ? "Active focused app â€” untouched for maximum performance."
                    : (group.HasAudioProtection
                        ? "Protected so audio & voice stay smooth."
                        : "Protected system or anti-cheat process.");
                drawer.Child = new TextBlock
                {
                    Text = msg,
                    FontFamily = ThemeTokens.TextFont,
                    FontSize = 11.5,
                    Foreground = ThemeTokens.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 2, 4, 2)
                };
                return drawer;
            }

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var autoBtn = FlyoutStyles.CreateDrawerPolicyButton("Auto", group.OverridePolicy == AppOverridePolicy.Auto, async () =>
                await _engine.SetAppOverrideAsync(group.AppKey, AppOverridePolicy.Auto));
            Grid.SetColumn(autoBtn, 0);

            var ecoreBtn = FlyoutStyles.CreateDrawerPolicyButton(isHybrid ? "E-Core" : "Low", group.OverridePolicy == AppOverridePolicy.ForceECore, async () =>
                await _engine.SetAppOverrideAsync(group.AppKey, AppOverridePolicy.ForceECore));
            Grid.SetColumn(ecoreBtn, 2);

            var ecoBtn = FlyoutStyles.CreateDrawerPolicyButton("Eco", group.OverridePolicy == AppOverridePolicy.ForceEco, async () =>
                await _engine.SetAppOverrideAsync(group.AppKey, AppOverridePolicy.ForceEco));
            Grid.SetColumn(ecoBtn, 4);

            var pinnedBtn = FlyoutStyles.CreateDrawerPolicyButton("Always Normal", group.OverridePolicy == AppOverridePolicy.AlwaysNormal, async () =>
                await _engine.SetAppOverrideAsync(group.AppKey, AppOverridePolicy.AlwaysNormal));
            Grid.SetColumn(pinnedBtn, 6);

            var trimBtn = FlyoutStyles.CreatePillButton("Free Up RAM", ThemeTokens.StatusTrimFillBrush, ThemeTokens.BorderSubtleBrush, ThemeTokens.StatusTrimBrush);
            trimBtn.Height = 32;
            trimBtn.FontSize = 11;
            trimBtn.Padding = new Thickness(7, 0, 7, 0);
            trimBtn.Click += async (s, e) =>
            {
                TrimResult res = await _engine.TrimAppRamAsync(group.AppKey);
                if (res != null && res.Ok)
                {
                    long mb = Math.Max(0L, res.FreedBytes / (1024L * 1024L));
                    _trimFeedbackByApp[group.AppKey] = mb > 0 ? "Freed " + mb + " MB" : "Trimmed";
                }
                else
                {
                    _trimFeedbackByApp[group.AppKey] = "Cannot trim";
                }
                if (_latestSnapshot != null) RebuildAppList(_latestSnapshot);
            };
            Grid.SetColumn(trimBtn, 8);

            row.Children.Add(autoBtn);
            row.Children.Add(ecoreBtn);
            row.Children.Add(ecoBtn);
            row.Children.Add(pinnedBtn);
            row.Children.Add(trimBtn);
            drawer.Child = row;
            return drawer;
        }

        private void ToggleRowDrawer(string appKey, int rowIndex)
        {
            _selectedRowIndex = rowIndex;
            _expandedAppKey = string.Equals(_expandedAppKey, appKey, StringComparison.OrdinalIgnoreCase)
                ? null
                : appKey;
            if (_latestSnapshot != null) RebuildAppList(_latestSnapshot);
        }

        private void UpdateFooter(EngineStateSnapshot snap)
        {
            if (snap.Memory != null && snap.Memory.TotalPhysicalBytes > 0)
            {
                double usedGb = snap.Memory.UsedPhysicalBytes / (1024.0 * 1024.0 * 1024.0);
                double totalGb = snap.Memory.TotalPhysicalBytes / (1024.0 * 1024.0 * 1024.0);
                _footerRamText.Text = string.Format("RAM: {0:F1} / {1:F1} GB", usedGb, totalGb);
            }
            if (snap.Settings != null)
            {
                _footerHotkeyText.Text = "Hotkey: " + UserSettingsDto.FormatHotkeyLabel(snap.Settings.HotkeyModifiers, snap.Settings.HotkeyVirtualKey);
            }
        }

        private void OnFlyoutPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_isCapturingHotkey)
            {
                e.Handled = true;
                Key actual = e.Key == Key.System ? e.SystemKey : e.Key;
                if (actual == Key.Escape)
                {
                    CancelHotkeyCapture();
                    return;
                }

                if (actual == Key.LeftCtrl || actual == Key.RightCtrl ||
                    actual == Key.LeftAlt || actual == Key.RightAlt ||
                    actual == Key.LeftShift || actual == Key.RightShift ||
                    actual == Key.LWin || actual == Key.RWin)
                {
                    return;
                }

                uint mods = 0;
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= 0x0002u;
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= 0x0001u;
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= 0x0004u;
                if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= 0x0008u;

                uint vk = (uint)KeyInterop.VirtualKeyFromKey(actual);
                bool isFunctionKey = vk >= 0x70u && vk <= 0x87u; // F1-F24
                if (mods == 0 && !isFunctionKey)
                {
                    _hotkeyErrorText.Text = "Include Ctrl, Alt, Shift, or Win (or use an F-key).";
                    _hotkeyErrorText.Visibility = Visibility.Visible;
                    return;
                }

                CommitCapturedHotkey(mods, vk);
                return;
            }

            if (e.Key == Key.OemComma && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                SetSettingsOpen(!_isSettingsOpen);
                return;
            }

            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_isSettingsOpen)
                {
                    SetSettingsOpen(false);
                }
                else if (_expandedAppKey != null)
                {
                    _expandedAppKey = null;
                    if (_latestSnapshot != null) RebuildAppList(_latestSnapshot);
                }
                else
                {
                    HideFlyout();
                }
                return;
            }

            if (_isSettingsOpen || _visibleRowOrder.Count == 0) return;

            if (e.Key == Key.Down)
            {
                e.Handled = true;
                _selectedRowIndex = Math.Min(_visibleRowOrder.Count - 1, _selectedRowIndex + 1);
                UpdateKeyboardSelectionVisuals();
            }
            else if (e.Key == Key.Up)
            {
                e.Handled = true;
                _selectedRowIndex = Math.Max(0, _selectedRowIndex - 1);
                UpdateKeyboardSelectionVisuals();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_selectedRowIndex >= 0 && _selectedRowIndex < _visibleRowOrder.Count)
                {
                    AppGroupSnapshot row = _visibleRowOrder[_selectedRowIndex];
                    if (row.CanFocus && row.RuntimeState != AppRuntimeState.Focused)
                    {
                        _engine.FocusAppAsync(row.AppKey);
                    }
                }
                else
                {
                    var _ = OnHeroActionClickedAsync();
                }
            }
            else if (e.Key == Key.Right || e.Key == Key.Space)
            {
                if (_selectedRowIndex >= 0 && _selectedRowIndex < _visibleRowOrder.Count)
                {
                    e.Handled = true;
                    ToggleRowDrawer(_visibleRowOrder[_selectedRowIndex].AppKey, _selectedRowIndex);
                }
            }
            else if (e.Key == Key.Left && _expandedAppKey != null)
            {
                e.Handled = true;
                _expandedAppKey = null;
                if (_latestSnapshot != null) RebuildAppList(_latestSnapshot);
            }
        }

        private void UpdateKeyboardSelectionVisuals()
        {
            for (int i = 0; i < _visibleRowBorders.Count; i++)
            {
                bool sel = i == _selectedRowIndex;
                _visibleRowBorders[i].BorderBrush = sel ? ThemeTokens.AccentRingBrush : ThemeTokens.BorderSubtleBrush;
                _visibleRowBorders[i].BorderThickness = sel ? new Thickness(1.5) : new Thickness(1);
                if (sel)
                {
                    _visibleRowBorders[i].BringIntoView();
                }
            }
        }
    }
}
