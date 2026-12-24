using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using FocusTray.Contracts;
using FocusTray.Core;
using FocusTray.UI;

namespace FocusTray
{
    internal static class Program
    {
        private const string SingleInstanceMutexName = @"Local\FocusTray_SingleInstance_v1";
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static int _shutdownStarted;
        private static FocusEngine _engine;
        private static TrayIconHost _trayHost;
        private static FlyoutWindow _flyout;
        private static HudToastWindow _toast;

        [STAThread]
        public static void Main(string[] args)
        {
            bool createdNew;
            using (var singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    uint wakeupMsg = RegisterWindowMessageW(TrayIconHost.WakeupMessageName);
                    if (wakeupMsg != 0)
                    {
                        PostMessageW(HWND_BROADCAST, wakeupMsg, IntPtr.Zero, IntPtr.Zero);
                    }
                    return;
                }

                var app = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown
                };

                // Ensure FocusEngine.Start() captures the live WPF UI DispatcherSynchronizationContext
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));

                _engine = new FocusEngine();
                _trayHost = new TrayIconHost();
                var iconCache = new IconCache();
                _flyout = new FlyoutWindow(_engine, _trayHost, iconCache);
                _toast = new HudToastWindow();

                // Pre-warm UI surfaces off-screen so tray clicks open in <30ms and HUD never steals focus
                _flyout.Prewarm();
                _toast.Prewarm();

                _engine.FocusStateChanged += payload =>
                {
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        EngineStateSnapshot snap = _engine.CurrentSnapshot;
                        bool showToast = snap == null || snap.Settings == null || snap.Settings.ShowHudToast;
                        if (showToast && payload != null)
                        {
                            _toast.ShowToast(payload);
                        }
                    }));
                };

                _engine.TrayStatusChanged += summary =>
                {
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _trayHost.UpdateStatus(summary);
                    }));
                };

                _engine.SnapshotUpdated += snapshot =>
                {
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_flyout.IsVisible)
                        {
                            _flyout.ApplySnapshot(snapshot);
                        }
                    }));
                };

                _trayHost.HotkeyPressed += () => _engine.OnHotkeyPressed();
                _trayHost.TrayLeftClicked += () => _flyout.ToggleAtAnchor(GetTrayAnchor(), openSettings: false);
                _trayHost.OpenFlyoutRequested += () => _flyout.ShowAtAnchor(GetTrayAnchor(), openSettings: false);
                _trayHost.OpenSettingsRequested += () => _flyout.ShowAtAnchor(GetTrayAnchor(), openSettings: true);
                _trayHost.WakeupRequested += () => _flyout.ShowAtAnchor(GetTrayAnchor(), openSettings: false);
                _trayHost.ToggleHeroRequested += () =>
                {
                    EngineStateSnapshot snap = _engine.CurrentSnapshot;
                    if (snap != null && snap.IsFocusActive)
                    {
                        _engine.RestoreAllAsync();
                    }
                    else
                    {
                        _engine.FocusForegroundCandidateAsync();
                    }
                };
                _trayHost.ThemeChanged += () => _flyout.RefreshThemeAppearance();

                _trayHost.SessionEndingRequested += () => ShutdownSynchronously(exitApp: false);
                _trayHost.ExitRequested += () => BeginGracefulShutdown(exitApp: true);
                _flyout.ExitRequested += () => BeginGracefulShutdown(exitApp: true);

                app.SessionEnding += (s, e) => ShutdownSynchronously(exitApp: false);
                app.DispatcherUnhandledException += (s, e) =>
                {
                    ShutdownSynchronously(exitApp: false);
                };
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    ShutdownSynchronously(exitApp: false);
                };

                _engine.Start(_trayHost.Hwnd);

                // First-run opt-in prompt for Start with Windows (never enables silently)
                var initialSnap = _engine.CurrentSnapshot;
                if (initialSnap != null && initialSnap.Settings != null &&
                    !initialSnap.Settings.HasPromptedStartup && !initialSnap.Settings.StartWithWindows)
                {
                    app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        if (Volatile.Read(ref _shutdownStarted) != 0) return;

                        var dialog = new StartupOptInDialog();
                        dialog.ShowDialog();

                        if (Volatile.Read(ref _shutdownStarted) != 0) return;

                        var next = (_engine.CurrentSnapshot != null && _engine.CurrentSnapshot.Settings != null)
                            ? _engine.CurrentSnapshot.Settings.Clone()
                            : new UserSettingsDto();
                        next.HasPromptedStartup = true;
                        next.StartWithWindows = dialog.EnableStartup;
                        _engine.UpdateSettingsAsync(next);
                    }));
                }

                app.Run();
            }
        }

        private static TrayIconHost.RECT? GetTrayAnchor()
        {
            TrayIconHost.RECT iconRect;
            return _trayHost.TryGetIconRect(out iconRect) ? (TrayIconHost.RECT?)iconRect : null;
        }

        private static void HideFlyoutSafe()
        {
            try
            {
                if (_flyout != null && _flyout.IsVisible)
                {
                    _flyout.HideFlyout();
                }
            }
            catch { }
        }

        private static void DisposeTraySafe()
        {
            try
            {
                if (_trayHost != null)
                {
                    _trayHost.Dispose();
                }
            }
            catch { }
        }

        private static async void BeginGracefulShutdown(bool exitApp)
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            {
                return;
            }

            HideFlyoutSafe();

            try
            {
                if (_engine != null)
                {
                    // Await asynchronously on UI thread so FocusEngine's _uiContext.Send cleanup never deadlocks
                    await System.Threading.Tasks.Task.WhenAny(
                        _engine.ShutdownAndRestoreAsync(),
                        System.Threading.Tasks.Task.Delay(1500));
                    _engine.Dispose();
                }
            }
            catch { }

            DisposeTraySafe();

            if (exitApp && Application.Current != null)
            {
                Application.Current.Shutdown(0);
            }
        }

        private static void ShutdownSynchronously(bool exitApp)
        {
            if (Interlocked.Exchange(ref _shutdownStarted, 1) == 0)
            {
                HideFlyoutSafe();

                try
                {
                    if (_engine != null)
                    {
                        var app = Application.Current;
                        if (app != null && app.Dispatcher.CheckAccess())
                        {
                            var frame = new DispatcherFrame();
                            var shutdownTask = _engine.ShutdownAndRestoreAsync();
                            shutdownTask.ContinueWith(_ => frame.Continue = false);
                            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(1500), DispatcherPriority.Send, (s, e) =>
                            {
                                ((DispatcherTimer)s).Stop();
                                frame.Continue = false;
                            }, app.Dispatcher);
                            timer.Start();
                            Dispatcher.PushFrame(frame);
                        }
                        else
                        {
                            _engine.ShutdownAndRestoreAsync().Wait(1500);
                        }
                        _engine.Dispose();
                    }
                }
                catch { }

                DisposeTraySafe();
            }

            if (exitApp && Application.Current != null)
            {
                Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (Application.Current != null)
                    {
                        Application.Current.Shutdown(0);
                    }
                }));
            }
        }
    }
}
