using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FocusTray.Contracts;

namespace FocusTray.Core
{
    public sealed class FocusEngine : IFocusEngine
    {
        private const int WatcherIntervalMs = 1500;
        private const int StateSaveDebounceMs = 500;

        private readonly object _gate = new object();
        private readonly uint _selfPid;
        private readonly CpuTopologyResult _topology;
        private readonly HotkeyManager _hotkeys = new HotkeyManager();
        private readonly ConcurrentDictionary<string, string> _displayNameCache =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<uint, ModifiedPidState> _modifiedByPid =
            new Dictionary<uint, ModifiedPidState>();
        private readonly Dictionary<uint, long> _knownPidCreationTimes =
            new Dictionary<uint, long>();
        private readonly Dictionary<string, DateTime> _lastActiveByAppKey =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, AppOverridePolicy> _overrides =
            new Dictionary<string, AppOverridePolicy>(StringComparer.OrdinalIgnoreCase);
        private UserSettingsDto _settings = new UserSettingsDto();

        private IntPtr _messageHwnd;
        private IntPtr _winEventHook;
        private NativeMethods.WinEventDelegate _winEventDelegate;

        private Timer _watcherTimer;
        private Timer _stateSaveTimer;
        private int _tickBusy;
        private int _disposed;

        private bool _isFocusActive;
        private bool _flyoutVisible;
        private string _focusedAppKey;
        private string _focusedDisplayName;
        private string _focusedExePath;
        private string _focusedWindowTitle;
        private DateTime _focusedStartedUtc;
        private ForegroundCandidateSnapshot _foregroundCandidate;
        private EngineStateSnapshot _currentSnapshot;

        public EngineStateSnapshot CurrentSnapshot
        {
            get
            {
                lock (_gate)
                {
                    return _currentSnapshot;
                }
            }
        }

        public event Action<HudToastPayload> FocusStateChanged;
        public event Action<EngineStateSnapshot> SnapshotUpdated;
        public event Action<TraySummaryDto> TrayStatusChanged;

        public FocusEngine()
        {
            _selfPid = NativeMethods.GetCurrentProcessId();
            _topology = CpuTopologyDetector.Detect();

            UserSettingsDto loadedSettings;
            Dictionary<string, AppOverridePolicy> loadedOverrides;
            StatePersistence.LoadSettings(out loadedSettings, out loadedOverrides);

            _settings = loadedSettings ?? new UserSettingsDto();
            _overrides = loadedOverrides ?? new Dictionary<string, AppOverridePolicy>(StringComparer.OrdinalIgnoreCase);

            _foregroundCandidate = new ForegroundCandidateSnapshot(
                string.Empty, "No Active Window", string.Empty, IntPtr.Zero, false, "Switch to an app window");

            _currentSnapshot = new EngineStateSnapshot(
                false,
                _topology.Info,
                null,
                _foregroundCandidate,
                Array.Empty<AppGroupSnapshot>(),
                ProcessScanner.ReadSystemMemory(0),
                0,
                0,
                _settings.Clone());
        }

        public void Start(IntPtr messageWindowHwnd)
        {
            _messageHwnd = messageWindowHwnd;
            _hotkeys.Attach(messageWindowHwnd, SynchronizationContext.Current);

            RecoverFromCrashState();

            string hkErr;
            _hotkeys.TryRegister(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey, out hkErr);

            _winEventDelegate = OnForegroundWinEvent;
            _winEventHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);

            _watcherTimer = new Timer(OnWatcherTick, null, Timeout.Infinite, Timeout.Infinite);
            _stateSaveTimer = new Timer(OnDebouncedSaveState, null, Timeout.Infinite, Timeout.Infinite);

            SeedInitialWindowZOrder();
            UpdateForegroundCandidateFromHwnd(NativeMethods.GetForegroundWindow());

            // Apply any persisted ForceECore / ForceEco overrides immediately
            Task.Run(() =>
            {
                ApplyAllPolicies(trimOnFocusPass: false);
                RefreshAndPublishSnapshot(publishAlways: true);
                PublishTraySummary();
            });
        }

        public void OnHotkeyPressed()
        {
            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
            bool activeNow;
            lock (_gate)
            {
                activeNow = _isFocusActive;
            }

            if (activeNow)
            {
                RestoreAllAsync();
                return;
            }

            ForegroundCandidateSnapshot immediate = InspectForegroundWindow(fgHwnd);
            if (immediate != null && immediate.CanFocus)
            {
                lock (_gate)
                {
                    _foregroundCandidate = immediate;
                }
                FocusAppAsync(immediate.AppKey);
                return;
            }

            ForegroundCandidateSnapshot fallback;
            lock (_gate)
            {
                fallback = _foregroundCandidate;
            }

            if (fallback != null && fallback.CanFocus)
            {
                FocusAppAsync(fallback.AppKey);
                return;
            }

            string reason = immediate != null && !string.IsNullOrEmpty(immediate.BlockReason)
                ? immediate.BlockReason
                : "Switch to an app window first";
            RaiseFocusStateChanged(new HudToastPayload(false, "Nothing to Focus", reason, ToastTone.Warning));
        }

        public void SetFlyoutVisible(bool visible)
        {
            lock (_gate)
            {
                _flyoutVisible = visible;
            }
            UpdateWatcherTimerState();
            if (visible)
            {
                RequestSnapshotRefreshAsync();
            }
        }

        public Task<bool> FocusForegroundCandidateAsync()
        {
            ForegroundCandidateSnapshot cand;
            lock (_gate)
            {
                cand = _foregroundCandidate;
            }

            if (cand == null || !cand.CanFocus || string.IsNullOrEmpty(cand.AppKey))
            {
                RaiseFocusStateChanged(new HudToastPayload(false, "Nothing to Focus", "Open or click an app first", ToastTone.Warning));
                return Task.FromResult(false);
            }

            return FocusAppAsync(cand.AppKey);
        }

        public Task<bool> FocusAppAsync(string appKey)
        {
            if (string.IsNullOrWhiteSpace(appKey))
                return Task.FromResult(false);

            return Task.Run(() => FocusAppInternal(appKey));
        }

        public Task RestoreAllAsync()
        {
            return Task.Run(() => RestoreAllInternal(reasonTitle: "Normal Mode Restored", emitToast: true));
        }

        public Task SetAppOverrideAsync(string appKey, AppOverridePolicy policy)
        {
            if (string.IsNullOrWhiteSpace(appKey))
                return Task.FromResult(0);

            return Task.Run(() =>
            {
                UserSettingsDto settingsSnap;
                Dictionary<string, AppOverridePolicy> overridesCopy;
                lock (_gate)
                {
                    if (policy == AppOverridePolicy.Auto)
                        _overrides.Remove(appKey);
                    else
                        _overrides[appKey] = policy;

                    settingsSnap = _settings.Clone();
                    overridesCopy = new Dictionary<string, AppOverridePolicy>(_overrides, StringComparer.OrdinalIgnoreCase);
                }

                StatePersistence.SaveSettings(settingsSnap, overridesCopy);
                ApplyAllPolicies(trimOnFocusPass: false);
                RefreshAndPublishSnapshot(publishAlways: true);
                PublishTraySummary();
            });
        }

        public Task<TrimResult> TrimAppRamAsync(string appKey)
        {
            if (string.IsNullOrWhiteSpace(appKey))
                return Task.FromResult(new TrimResult(false, 0, "Invalid app"));

            return Task.Run(() =>
            {
                string focusedKey;
                bool protectAudio;
                AppOverridePolicy policy;
                lock (_gate)
                {
                    focusedKey = _focusedAppKey;
                    protectAudio = _settings.ProtectAudio;
                    if (!_overrides.TryGetValue(appKey, out policy))
                        policy = AppOverridePolicy.Auto;
                }

                if (!string.IsNullOrEmpty(focusedKey) &&
                    appKey.Equals(focusedKey, StringComparison.OrdinalIgnoreCase))
                {
                    return new TrimResult(false, 0, "Focused app is protected");
                }

                if (policy == AppOverridePolicy.AlwaysNormal)
                {
                    return new TrimResult(false, 0, "Always Normal app is protected");
                }

                var wasapiPids = protectAudio ? ProcessProtector.GetActiveWasapiAudioPids() : new HashSet<uint>();
                var procs = ProcessScanner.ScanLiveProcesses(_selfPid, wasapiPids, protectAudio);

                long wsBefore = 0;
                int trimmed = 0;

                foreach (var p in procs)
                {
                    if (!p.AppKey.Equals(appKey, StringComparison.OrdinalIgnoreCase)) continue;
                    wsBefore += p.WorkingSetBytes;

                    if (p.StaticShield != ProcessShieldKind.None || p.IsAudioService || p.IsWasapiActive)
                        continue;
                    if (protectAudio && p.IsCommsOrMedia)
                        continue;

                    IntPtr h = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_QUOTA,
                        false,
                        p.Pid);
                    if (h != IntPtr.Zero)
                    {
                        try
                        {
                            if (NativeMethods.EmptyWorkingSet(h))
                                trimmed++;
                        }
                        finally
                        {
                            NativeMethods.CloseHandle(h);
                        }
                    }
                }

                if (trimmed == 0)
                {
                    return new TrimResult(false, 0, "Protected or system app cannot be trimmed");
                }

                Thread.Sleep(100);
                long wsAfter = 0;
                foreach (var p in ProcessScanner.ScanLiveProcesses(_selfPid, null, false))
                {
                    if (p.AppKey.Equals(appKey, StringComparison.OrdinalIgnoreCase))
                        wsAfter += p.WorkingSetBytes;
                }

                long freed = Math.Max(0L, wsBefore - wsAfter);
                RefreshAndPublishSnapshot(publishAlways: true);
                return new TrimResult(true, freed, null);
            });
        }

        public Task RequestSnapshotRefreshAsync()
        {
            return Task.Run(() => RefreshAndPublishSnapshot(publishAlways: true));
        }

        public Task<SettingsApplyResult> UpdateSettingsAsync(UserSettingsDto next)
        {
            if (next == null)
                return Task.FromResult(new SettingsApplyResult(false, "Invalid settings"));

            return Task.Run(() =>
            {
                UserSettingsDto oldSettings;
                Dictionary<string, AppOverridePolicy> overridesCopy;
                lock (_gate)
                {
                    oldSettings = _settings.Clone();
                    overridesCopy = new Dictionary<string, AppOverridePolicy>(_overrides, StringComparer.OrdinalIgnoreCase);
                }

                bool hotkeyChanged = oldSettings.HotkeyModifiers != next.HotkeyModifiers ||
                                     oldSettings.HotkeyVirtualKey != next.HotkeyVirtualKey;

                if (hotkeyChanged)
                {
                    string hkErr = _hotkeys.Update(
                        oldSettings.HotkeyModifiers,
                        oldSettings.HotkeyVirtualKey,
                        next.HotkeyModifiers,
                        next.HotkeyVirtualKey);

                    if (!string.IsNullOrEmpty(hkErr))
                    {
                        return new SettingsApplyResult(false, hkErr);
                    }
                }

                if (oldSettings.StartWithWindows != next.StartWithWindows)
                {
                    string exePath = ProcessProtector.TryQueryExePath(_selfPid);
                    StatePersistence.ApplyStartupRegistry(next.StartWithWindows, exePath);
                }

                UserSettingsDto applied = next.Clone();
                lock (_gate)
                {
                    _settings = applied;
                }

                StatePersistence.SaveSettings(applied, overridesCopy);
                ApplyAllPolicies(trimOnFocusPass: false);
                UpdateWatcherTimerState();
                RefreshAndPublishSnapshot(publishAlways: true);
                PublishTraySummary();

                return new SettingsApplyResult(true, null);
            });
        }

        public Task ShutdownAndRestoreAsync()
        {
            return Task.Run(() =>
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                try
                {
                    if (_watcherTimer != null) _watcherTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    if (_stateSaveTimer != null) _stateSaveTimer.Change(Timeout.Infinite, Timeout.Infinite);
                }
                catch { }

                RestoreAllInternal(reasonTitle: null, emitToast: false);
                CleanupNativeHooks();
            });
        }

        public void Dispose()
        {
            try
            {
                ShutdownAndRestoreAsync().Wait(1500);
            }
            catch { }

            if (_watcherTimer != null) _watcherTimer.Dispose();
            if (_stateSaveTimer != null) _stateSaveTimer.Dispose();
        }

        private bool FocusAppInternal(string appKey)
        {
            var wasapiPids = _settings.ProtectAudio ? ProcessProtector.GetActiveWasapiAudioPids() : new HashSet<uint>();
            var liveProcs = ProcessScanner.ScanLiveProcesses(_selfPid, wasapiPids, _settings.ProtectAudio);
            var windows = ProcessScanner.ScanVisibleWindows();

            string displayName = null;
            string exePath = null;
            string winTitle = string.Empty;
            bool foundTarget = false;
            bool trimOnFocus;

            foreach (var p in liveProcs)
            {
                if (!p.AppKey.Equals(appKey, StringComparison.OrdinalIgnoreCase)) continue;

                if (p.StaticShield == ProcessShieldKind.ShellOrSystem ||
                    p.StaticShield == ProcessShieldKind.OemOrAudioDaemon)
                {
                    RaiseFocusStateChanged(new HudToastPayload(false, "Cannot Focus", "System process is protected", ToastTone.Warning));
                    return false;
                }

                foundTarget = true;
                exePath = p.ExePath;
                displayName = GetCachedDisplayName(p.AppKey, p.ExePath, p.ProcessName);
                break;
            }

            if (!foundTarget)
            {
                RaiseFocusStateChanged(new HudToastPayload(false, "App Not Running", "Target app has already closed", ToastTone.Warning));
                return false;
            }

            foreach (var w in windows)
            {
                foreach (var p in liveProcs)
                {
                    if (p.Pid == w.Pid && p.AppKey.Equals(appKey, StringComparison.OrdinalIgnoreCase))
                    {
                        winTitle = w.Title ?? string.Empty;
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(winTitle)) break;
            }

            lock (_gate)
            {
                _isFocusActive = true;
                _focusedAppKey = appKey;
                _focusedDisplayName = displayName;
                _focusedExePath = exePath ?? string.Empty;
                _focusedWindowTitle = winTitle;
                _focusedStartedUtc = DateTime.UtcNow;
                trimOnFocus = _settings.TrimOnFocus;

                _knownPidCreationTimes.Clear();
                foreach (var p in liveProcs)
                    _knownPidCreationTimes[p.Pid] = p.CreationTime;
            }

            long trimmedBytes = ApplyAllPolicies(trimOnFocusPass: trimOnFocus, liveProcsPreScanned: liveProcs);
            SaveActiveStateNow();
            UpdateWatcherTimerState();

            EngineStateSnapshot snap = RefreshAndPublishSnapshot(publishAlways: true);
            PublishTraySummary();

            string targetLabel = _topology.Info.IsHybridCpu ? "efficiency cores" : "low priority";
            string audioSuffix = _settings.ProtectAudio ? " • Audio safe" : string.Empty;
            string subtitle = trimmedBytes > 1048576
                ? string.Format("Freed ~{0} MB • {1} apps on {2}", Math.Round(trimmedBytes / 1048576.0), snap.ParkedAppCount, targetLabel)
                : string.Format("{0} background {1} on {2}{3}",
                    snap.ParkedAppCount,
                    snap.ParkedAppCount == 1 ? "app" : "apps",
                    targetLabel,
                    audioSuffix);

            RaiseFocusStateChanged(new HudToastPayload(true, "Focus Active • " + displayName, subtitle, ToastTone.FocusOn));
            return true;
        }

        private void RestoreAllInternal(string reasonTitle, bool emitToast)
        {
            List<ModifiedPidState> toRestore;
            lock (_gate)
            {
                _isFocusActive = false;
                _focusedAppKey = null;
                _focusedDisplayName = null;
                _focusedExePath = null;
                _focusedWindowTitle = null;
                _knownPidCreationTimes.Clear();

                toRestore = new List<ModifiedPidState>(_modifiedByPid.Values);
                _modifiedByPid.Clear();
            }

            foreach (var rec in toRestore)
                ProcessThrottler.RestoreSingleProcess(rec);

            ApplyAllPolicies(trimOnFocusPass: false);

            bool anyRemaining;
            lock (_gate)
            {
                anyRemaining = _modifiedByPid.Count > 0;
            }
            if (!anyRemaining)
                StatePersistence.DeleteActiveState();
            else
                SaveActiveStateNow();

            UpdateWatcherTimerState();
            RefreshAndPublishSnapshot(publishAlways: true);
            PublishTraySummary();

            if (emitToast && !string.IsNullOrEmpty(reasonTitle))
            {
                string sub = _topology.Info.IsHybridCpu
                    ? "All background apps returned to all cores"
                    : "All background apps returned to Normal priority";
                RaiseFocusStateChanged(new HudToastPayload(false, reasonTitle, sub, ToastTone.Restored));
            }
        }

        private long ApplyAllPolicies(bool trimOnFocusPass, List<LiveProcessInfo> liveProcsPreScanned = null)
        {
            bool focusActive;
            string focusedKey;
            UserSettingsDto settings;
            Dictionary<string, AppOverridePolicy> overrides;
            lock (_gate)
            {
                focusActive = _isFocusActive;
                focusedKey = _focusedAppKey;
                settings = _settings.Clone();
                overrides = new Dictionary<string, AppOverridePolicy>(_overrides, StringComparer.OrdinalIgnoreCase);
            }

            var wasapiPids = settings.ProtectAudio ? ProcessProtector.GetActiveWasapiAudioPids() : new HashSet<uint>();
            var procs = liveProcsPreScanned ?? ProcessScanner.ScanLiveProcesses(_selfPid, wasapiPids, settings.ProtectAudio);

            long trimWsBefore = 0;
            int trimmedCount = 0;
            bool stateDirty = false;
            var livePidKeys = new HashSet<uint>();

            foreach (var p in procs)
            {
                livePidKeys.Add(p.Pid);

                bool isFocused = focusActive && !string.IsNullOrEmpty(focusedKey) &&
                                 p.AppKey.Equals(focusedKey, StringComparison.OrdinalIgnoreCase);

                if (isFocused || p.StaticShield != ProcessShieldKind.None)
                {
                    RestoreIfTracked(p.Pid, p.CreationTime, ref stateDirty);
                    continue;
                }

                if (settings.ProtectAudio && (p.IsAudioService || p.IsWasapiActive))
                {
                    RestoreIfTracked(p.Pid, p.CreationTime, ref stateDirty);
                    continue;
                }

                AppOverridePolicy policy;
                if (!overrides.TryGetValue(p.AppKey, out policy))
                    policy = AppOverridePolicy.Auto;

                if (policy == AppOverridePolicy.AlwaysNormal)
                {
                    RestoreIfTracked(p.Pid, p.CreationTime, ref stateDirty);
                    continue;
                }

                bool shouldConstrain = policy == AppOverridePolicy.ForceECore ||
                                       policy == AppOverridePolicy.ForceEco ||
                                       (focusActive && policy == AppOverridePolicy.Auto);

                if (!shouldConstrain)
                {
                    RestoreIfTracked(p.Pid, p.CreationTime, ref stateDirty);
                    continue;
                }

                bool wantEcoQoS = policy == AppOverridePolicy.ForceEco;
                bool keepCommsNormalPriority = settings.ProtectAudio && p.IsCommsOrMedia && policy == AppOverridePolicy.Auto;

                if (keepCommsNormalPriority)
                {
                    if (_topology.Info.IsHybridCpu && _topology.ECoreCpuSetIds.Length > 0)
                    {
                        ApplyAndTrack(p, useSoftCpuSets: true, applyAffinity: false, belowNormal: false, ecoQoS: false, trimRam: false, ref stateDirty);
                    }
                    continue;
                }

                if (trimOnFocusPass && !p.IsCommsOrMedia)
                    trimWsBefore += p.WorkingSetBytes;

                bool useSoft = settings.UseSoftCpuSets || !_topology.Info.IsHybridCpu;
                bool applyAff = _topology.Info.IsHybridCpu && !settings.UseSoftCpuSets;
                bool doTrim = trimOnFocusPass && !p.IsCommsOrMedia;

                if (ApplyAndTrack(p, useSoftCpuSets: useSoft, applyAffinity: applyAff, belowNormal: true, ecoQoS: wantEcoQoS, trimRam: doTrim, ref stateDirty) && doTrim)
                {
                    trimmedCount++;
                }
            }

            // Prune exited PIDs
            lock (_gate)
            {
                var exited = new List<uint>();
                foreach (var kv in _modifiedByPid)
                {
                    if (!livePidKeys.Contains(kv.Key))
                        exited.Add(kv.Key);
                }
                foreach (uint pid in exited)
                {
                    _modifiedByPid.Remove(pid);
                    stateDirty = true;
                }
            }

            if (stateDirty)
                ScheduleDebouncedStateSave();

            if (trimOnFocusPass && trimmedCount > 0)
            {
                Thread.Sleep(100);
                long trimWsAfter = 0;
                foreach (var p in ProcessScanner.ScanLiveProcesses(_selfPid, null, false))
                {
                    bool isFocused = focusActive && !string.IsNullOrEmpty(focusedKey) &&
                                     p.AppKey.Equals(focusedKey, StringComparison.OrdinalIgnoreCase);
                    if (!isFocused && p.StaticShield == ProcessShieldKind.None && !p.IsCommsOrMedia)
                    {
                        AppOverridePolicy pol;
                        if (!overrides.TryGetValue(p.AppKey, out pol)) pol = AppOverridePolicy.Auto;
                        if (pol != AppOverridePolicy.AlwaysNormal)
                            trimWsAfter += p.WorkingSetBytes;
                    }
                }
                return Math.Max(0L, trimWsBefore - trimWsAfter);
            }

            return 0L;
        }

        private bool ApplyAndTrack(
            LiveProcessInfo p,
            bool useSoftCpuSets,
            bool applyAffinity,
            bool belowNormal,
            bool ecoQoS,
            bool trimRam,
            ref bool stateDirty)
        {
            ModifiedPidState existing;
            lock (_gate)
            {
                _modifiedByPid.TryGetValue(p.Pid, out existing);
            }

            ModifiedPidState updated;
            bool touched = ProcessThrottler.ApplyConstraint(
                _topology, p, existing, useSoftCpuSets, applyAffinity, belowNormal, ecoQoS, trimRam, out updated);

            if (touched && updated != null)
            {
                lock (_gate)
                {
                    _modifiedByPid[p.Pid] = updated;
                }
                stateDirty = true;
            }

            return touched;
        }

        private void RestoreIfTracked(uint pid, long creationTime, ref bool stateDirty)
        {
            ModifiedPidState rec;
            lock (_gate)
            {
                if (!_modifiedByPid.TryGetValue(pid, out rec))
                    return;
                _modifiedByPid.Remove(pid);
            }

            stateDirty = true;
            if (rec.CreationTimeFileTime == creationTime)
                ProcessThrottler.RestoreSingleProcess(rec);
        }

        private void OnWatcherTick(object state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (Interlocked.CompareExchange(ref _tickBusy, 1, 0) != 0) return;

            try
            {
                bool focusActive, flyoutOpen, autoCatch, autoRestore;
                string focusedKey;
                lock (_gate)
                {
                    focusActive = _isFocusActive;
                    flyoutOpen = _flyoutVisible;
                    autoCatch = _settings.AutoCatchChildren;
                    autoRestore = _settings.AutoRestoreOnFocusedExit;
                    focusedKey = _focusedAppKey;
                }

                if (!focusActive && !flyoutOpen)
                {
                    UpdateWatcherTimerState();
                    return;
                }

                if (focusActive)
                {
                    uint[] pids = ProcessScanner.EnumerateRawPids();
                    bool focusedStillAlive = false;
                    bool hasNewPids = false;
                    var currentPidTimes = new Dictionary<uint, long>(pids.Length);

                    foreach (uint pid in pids)
                    {
                        if (pid <= 4 || pid == _selfPid) continue;
                        IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                        if (h == IntPtr.Zero) continue;
                        try
                        {
                            long c, e, k, u;
                            if (!NativeMethods.GetProcessTimes(h, out c, out e, out k, out u)) continue;
                            currentPidTimes[pid] = c;

                            long prevC;
                            if (!_knownPidCreationTimes.TryGetValue(pid, out prevC) || prevC != c)
                                hasNewPids = true;

                            if (!focusedStillAlive && !string.IsNullOrEmpty(focusedKey))
                            {
                                string exe = ProcessProtector.TryQueryExePath(h);
                                string key = ProcessProtector.ComputeAppKey(exe, null);
                                if (key.Equals(focusedKey, StringComparison.OrdinalIgnoreCase))
                                    focusedStillAlive = true;
                            }
                        }
                        finally
                        {
                            NativeMethods.CloseHandle(h);
                        }
                    }

                    if (autoRestore && !focusedStillAlive)
                    {
                        RestoreAllInternal(reasonTitle: "Focused App Closed — Normal Restored", emitToast: true);
                        return;
                    }

                    lock (_gate)
                    {
                        _knownPidCreationTimes.Clear();
                        foreach (var kv in currentPidTimes)
                            _knownPidCreationTimes[kv.Key] = kv.Value;
                    }

                    if (autoCatch && hasNewPids)
                    {
                        ApplyAllPolicies(trimOnFocusPass: false);
                        PublishTraySummary();
                    }
                }

                if (flyoutOpen)
                    RefreshAndPublishSnapshot(publishAlways: true);
            }
            catch
            {
                // Keep background watcher resilient
            }
            finally
            {
                Interlocked.Exchange(ref _tickBusy, 0);
            }
        }

        private EngineStateSnapshot RefreshAndPublishSnapshot(bool publishAlways)
        {
            bool focusActive;
            string focusedKey, focusedDisplay, focusedExe, focusedWinTitle;
            DateTime focusedStart;
            ForegroundCandidateSnapshot fgCand;
            UserSettingsDto settings;
            Dictionary<string, AppOverridePolicy> overrides;
            Dictionary<uint, ModifiedPidState> modSnap;
            Dictionary<string, DateTime> lastActiveSnap;

            lock (_gate)
            {
                focusActive = _isFocusActive;
                focusedKey = _focusedAppKey;
                focusedDisplay = _focusedDisplayName;
                focusedExe = _focusedExePath;
                focusedWinTitle = _focusedWindowTitle;
                focusedStart = _focusedStartedUtc;
                fgCand = _foregroundCandidate;
                settings = _settings.Clone();
                overrides = new Dictionary<string, AppOverridePolicy>(_overrides, StringComparer.OrdinalIgnoreCase);
                modSnap = new Dictionary<uint, ModifiedPidState>(_modifiedByPid);
                lastActiveSnap = new Dictionary<string, DateTime>(_lastActiveByAppKey, StringComparer.OrdinalIgnoreCase);
            }

            var wasapiPids = settings.ProtectAudio ? ProcessProtector.GetActiveWasapiAudioPids() : new HashSet<uint>();
            var procs = ProcessScanner.ScanLiveProcesses(_selfPid, wasapiPids, settings.ProtectAudio);
            var windows = ProcessScanner.ScanVisibleWindows();

            var windowByPid = new Dictionary<uint, WindowScanEntry>();
            foreach (var w in windows)
            {
                if (!windowByPid.ContainsKey(w.Pid))
                    windowByPid[w.Pid] = w;
            }

            var grouped = new Dictionary<string, List<LiveProcessInfo>>(StringComparer.OrdinalIgnoreCase);
            long selfWs = 0;

            foreach (var p in procs)
            {
                if (p.Pid == _selfPid)
                {
                    selfWs = p.WorkingSetBytes;
                    continue;
                }
                if (p.StaticShield == ProcessShieldKind.ShellOrSystem ||
                    p.StaticShield == ProcessShieldKind.OemOrAudioDaemon ||
                    p.SessionId == 0)
                {
                    continue;
                }

                List<LiveProcessInfo> list;
                if (!grouped.TryGetValue(p.AppKey, out list))
                {
                    list = new List<LiveProcessInfo>();
                    grouped[p.AppKey] = list;
                }
                list.Add(p);
            }

            var groups = new List<AppGroupSnapshot>(grouped.Count);
            int parkedCount = 0;
            int audioProtectedCount = 0;

            foreach (var kv in grouped)
            {
                string key = kv.Key;
                var list = kv.Value;
                LiveProcessInfo primary = list[0];

                long totalWs = 0;
                bool hasVisibleWindow = false;
                int bestZOrder = int.MaxValue;
                bool hasAudio = false;
                bool anyModifiable = false;
                bool anyModifiedAffinityOrCpu = false;
                bool anyModifiedEco = false;
                bool allAntiCheat = true;

                foreach (var p in list)
                {
                    totalWs += p.WorkingSetBytes;
                    if (p.IsAudioService || p.IsWasapiActive) hasAudio = true;
                    if (p.StaticShield != ProcessShieldKind.AntiCheatGame) allAntiCheat = false;
                    if (p.StaticShield == ProcessShieldKind.None && p.CanAccessSetInfo) anyModifiable = true;

                    WindowScanEntry win;
                    if (windowByPid.TryGetValue(p.Pid, out win))
                    {
                        hasVisibleWindow = true;
                        if (win.ZOrderRank < bestZOrder) bestZOrder = win.ZOrderRank;
                    }

                    ModifiedPidState m;
                    if (modSnap.TryGetValue(p.Pid, out m))
                    {
                        if (m.AppliedAffinity || m.AppliedCpuSets || m.AppliedPriority) anyModifiedAffinityOrCpu = true;
                        if (m.AppliedEcoQoS) anyModifiedEco = true;
                    }
                }

                if (settings.ProtectAudio && primary.IsCommsOrMedia)
                    hasAudio = true;

                bool isFocused = focusActive && !string.IsNullOrEmpty(focusedKey) &&
                                 key.Equals(focusedKey, StringComparison.OrdinalIgnoreCase);

                AppOverridePolicy policy;
                if (!overrides.TryGetValue(key, out policy))
                    policy = AppOverridePolicy.Auto;

                AppCategory category = isFocused
                    ? AppCategory.Focused
                    : (hasVisibleWindow ? AppCategory.ActiveWindow : AppCategory.Background);

                AppRuntimeState runtimeState;
                if (isFocused)
                    runtimeState = AppRuntimeState.Focused;
                else if (allAntiCheat || !anyModifiable)
                    runtimeState = AppRuntimeState.SystemProtected;
                else if (hasAudio && primary.IsCommsOrMedia && settings.ProtectAudio && focusActive && policy == AppOverridePolicy.Auto)
                    runtimeState = AppRuntimeState.AudioProtected;
                else if (anyModifiedEco)
                    runtimeState = AppRuntimeState.Eco;
                else if (anyModifiedAffinityOrCpu)
                    runtimeState = AppRuntimeState.ECore;
                else
                    runtimeState = AppRuntimeState.Normal;

                if (runtimeState == AppRuntimeState.ECore || runtimeState == AppRuntimeState.Eco)
                    parkedCount++;
                if (hasAudio)
                    audioProtectedCount++;

                DateTime lastActive = DateTime.MinValue;
                DateTime recorded;
                if (lastActiveSnap.TryGetValue(key, out recorded))
                    lastActive = recorded;
                else if (bestZOrder < int.MaxValue)
                    lastActive = DateTime.UtcNow.AddSeconds(-bestZOrder);

                string dispName = GetCachedDisplayName(key, primary.ExePath, primary.ProcessName);
                bool canFocus = primary.StaticShield == ProcessShieldKind.None ||
                                primary.StaticShield == ProcessShieldKind.AntiCheatGame;
                bool canModifyThrottle = !isFocused && anyModifiable && !allAntiCheat;

                groups.Add(new AppGroupSnapshot(
                    key, dispName, primary.ExePath ?? string.Empty, category, list.Count, totalWs,
                    policy, runtimeState, canFocus, canModifyThrottle, hasAudio, lastActive));
            }

            groups.Sort((a, b) =>
            {
                int catCmp = ((int)a.Category).CompareTo((int)b.Category);
                if (catCmp != 0) return catCmp;

                if (a.Category == AppCategory.ActiveWindow)
                {
                    int timeCmp = b.LastActiveUtc.CompareTo(a.LastActiveUtc);
                    if (timeCmp != 0) return timeCmp;
                }

                int wsCmp = b.TotalWorkingSetBytes.CompareTo(a.TotalWorkingSetBytes);
                if (wsCmp != 0) return wsCmp;

                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            FocusedAppSnapshot focusedSnap = focusActive && !string.IsNullOrEmpty(focusedKey)
                ? new FocusedAppSnapshot(focusedKey, focusedDisplay ?? focusedKey, focusedExe ?? string.Empty, focusedWinTitle ?? string.Empty, focusedStart)
                : null;

            var snapshot = new EngineStateSnapshot(
                focusActive, _topology.Info, focusedSnap, fgCand, groups.AsReadOnly(),
                ProcessScanner.ReadSystemMemory(selfWs), parkedCount, audioProtectedCount, settings);

            lock (_gate)
            {
                _currentSnapshot = snapshot;
            }

            if (publishAlways)
            {
                var handler = SnapshotUpdated;
                if (handler != null) handler(snapshot);
            }

            return snapshot;
        }

        private void SeedInitialWindowZOrder()
        {
            try
            {
                var windows = ProcessScanner.ScanVisibleWindows();
                DateTime now = DateTime.UtcNow;
                lock (_gate)
                {
                    foreach (var w in windows)
                    {
                        if (w.Pid == _selfPid) continue;
                        string exe = ProcessProtector.TryQueryExePath(w.Pid);
                        if (string.IsNullOrEmpty(exe)) continue;
                        string procName = ProcessProtector.NormalizeProcessName(exe);
                        var shield = ProcessProtector.ClassifyStaticShield(w.Pid, _selfPid, 1, procName);
                        if (shield == ProcessShieldKind.ShellOrSystem || shield == ProcessShieldKind.OemOrAudioDaemon)
                            continue;

                        string key = ProcessProtector.ComputeAppKey(exe, procName);
                        if (!_lastActiveByAppKey.ContainsKey(key))
                            _lastActiveByAppKey[key] = now.AddSeconds(-w.ZOrderRank);
                    }
                }
            }
            catch { }
        }

        private void OnForegroundWinEvent(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND || hwnd == IntPtr.Zero)
                return;

            UpdateForegroundCandidateFromHwnd(hwnd);
        }

        private void UpdateForegroundCandidateFromHwnd(IntPtr hwnd)
        {
            var cand = InspectForegroundWindow(hwnd);
            if (cand != null && cand.CanFocus)
            {
                lock (_gate)
                {
                    _foregroundCandidate = cand;
                    _lastActiveByAppKey[cand.AppKey] = DateTime.UtcNow;
                }
            }
        }

        private ForegroundCandidateSnapshot InspectForegroundWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == _messageHwnd)
                return null;

            uint pid = ProcessProtector.ResolveWindowAppPid(hwnd);
            if (pid == 0 || pid == _selfPid)
                return null;

            uint sessionId = 0;
            NativeMethods.ProcessIdToSessionId(pid, out sessionId);

            string exePath = ProcessProtector.TryQueryExePath(pid);
            string procName = ProcessProtector.NormalizeProcessName(exePath);

            var cls = new System.Text.StringBuilder(128);
            NativeMethods.GetClassNameW(hwnd, cls, cls.Capacity);
            string className = cls.ToString();
            if (className == "Shell_TrayWnd" ||
                className == "Shell_SecondaryTrayWnd" ||
                className == "NotifyIconOverflowWindow" ||
                className == "TaskListThumbnailWnd" ||
                className == "Progman" ||
                className == "WorkerW")
            {
                return new ForegroundCandidateSnapshot(string.Empty, "Desktop / Shell", string.Empty, hwnd, false, "Desktop / Shell cannot be focused");
            }

            ProcessShieldKind shield = ProcessProtector.ClassifyStaticShield(pid, _selfPid, sessionId, procName);
            if (shield == ProcessShieldKind.ShellOrSystem || shield == ProcessShieldKind.OemOrAudioDaemon)
                return new ForegroundCandidateSnapshot(string.Empty, procName, exePath ?? string.Empty, hwnd, false, "System window cannot be focused");

            string appKey = ProcessProtector.ComputeAppKey(exePath, procName);
            string displayName = GetCachedDisplayName(appKey, exePath, procName);
            return new ForegroundCandidateSnapshot(appKey, displayName, exePath ?? string.Empty, hwnd, true, null);
        }

        private string GetCachedDisplayName(string appKey, string exePath, string procName)
        {
            string cached;
            if (_displayNameCache.TryGetValue(appKey, out cached))
                return cached;

            string friendly = ProcessProtector.GetFriendlyDisplayName(exePath, procName);
            _displayNameCache[appKey] = friendly;
            return friendly;
        }

        private void RecoverFromCrashState()
        {
            ActiveStateFile saved = StatePersistence.LoadActiveState();
            if (saved == null) return;

            try
            {
                long currentBoot = StatePersistence.GetKernelBootTimeFileTime();
                if (currentBoot == 0 || saved.BootTimeFileTime != currentBoot)
                {
                    StatePersistence.DeleteActiveState();
                    return;
                }

                if (saved.ModifiedProcesses != null)
                {
                    foreach (var p in saved.ModifiedProcesses)
                    {
                        if (p == null || p.Pid <= 4) continue;
                        ProcessThrottler.RestoreSingleProcess(new ModifiedPidState
                        {
                            Pid = p.Pid,
                            CreationTimeFileTime = p.CreationTimeFileTime,
                            ExePath = p.ExePath,
                            OriginalAffinity = p.OriginalAffinity,
                            OriginalPriority = p.OriginalPriority,
                            AppliedAffinity = p.AppliedAffinity,
                            AppliedCpuSets = p.AppliedCpuSets,
                            AppliedPriority = p.AppliedPriority,
                            AppliedEcoQoS = p.AppliedEcoQoS
                        });
                    }
                }
            }
            finally
            {
                StatePersistence.DeleteActiveState();
            }
        }

        private void ScheduleDebouncedStateSave()
        {
            if (_stateSaveTimer != null && Volatile.Read(ref _disposed) == 0)
                _stateSaveTimer.Change(StateSaveDebounceMs, Timeout.Infinite);
        }

        private void OnDebouncedSaveState(object state)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            SaveActiveStateNow();
        }

        private void SaveActiveStateNow()
        {
            List<PersistedProcessRecord> list;
            string focusedKey;
            lock (_gate)
            {
                if (_modifiedByPid.Count == 0)
                {
                    StatePersistence.DeleteActiveState();
                    return;
                }

                focusedKey = _focusedAppKey ?? string.Empty;
                list = new List<PersistedProcessRecord>(_modifiedByPid.Count);
                foreach (var m in _modifiedByPid.Values)
                {
                    list.Add(new PersistedProcessRecord
                    {
                        Pid = m.Pid,
                        CreationTimeFileTime = m.CreationTimeFileTime,
                        ExePath = m.ExePath,
                        OriginalAffinity = m.OriginalAffinity,
                        OriginalPriority = m.OriginalPriority,
                        AppliedAffinity = m.AppliedAffinity,
                        AppliedCpuSets = m.AppliedCpuSets,
                        AppliedPriority = m.AppliedPriority,
                        AppliedEcoQoS = m.AppliedEcoQoS
                    });
                }
            }

            StatePersistence.SaveActiveState(new ActiveStateFile
            {
                BootTimeFileTime = StatePersistence.GetKernelBootTimeFileTime(),
                FocusedAppKey = focusedKey,
                ModifiedProcesses = list
            });
        }

        private void UpdateWatcherTimerState()
        {
            if (_watcherTimer == null || Volatile.Read(ref _disposed) != 0) return;
            bool needTimer;
            lock (_gate)
            {
                needTimer = _isFocusActive || _flyoutVisible;
            }
            _watcherTimer.Change(needTimer ? WatcherIntervalMs : Timeout.Infinite, needTimer ? WatcherIntervalMs : Timeout.Infinite);
        }

        private void PublishTraySummary()
        {
            TraySummaryDto dto;
            lock (_gate)
            {
                int parked = _currentSnapshot != null ? _currentSnapshot.ParkedAppCount : 0;
                dto = new TraySummaryDto(
                    _isFocusActive,
                    _focusedDisplayName ?? string.Empty,
                    parked,
                    UserSettingsDto.FormatHotkeyLabel(_settings.HotkeyModifiers, _settings.HotkeyVirtualKey),
                    _topology.Info.IsHybridCpu);
            }

            var handler = TrayStatusChanged;
            if (handler != null) handler(dto);
        }

        private void RaiseFocusStateChanged(HudToastPayload payload)
        {
            var handler = FocusStateChanged;
            if (handler != null) handler(payload);
        }

        private void CleanupNativeHooks()
        {
            _hotkeys.Unregister();
            _hotkeys.RunOnUiThreadSync(() =>
            {
                if (_winEventHook != IntPtr.Zero)
                {
                    NativeMethods.UnhookWinEvent(_winEventHook);
                    _winEventHook = IntPtr.Zero;
                }
            });
        }
    }
}
