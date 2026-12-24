using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FocusTray.Contracts
{
    public enum AppCategory
    {
        Focused = 0,
        ActiveWindow = 1,
        Background = 2
    }

    public enum AppOverridePolicy
    {
        Auto = 0,
        AlwaysNormal = 1,
        ForceECore = 2,
        ForceEco = 3
    }

    public enum AppRuntimeState
    {
        Focused = 0,
        Normal = 1,
        ECore = 2,
        Eco = 3,
        AudioProtected = 4,
        SystemProtected = 5
    }

    public enum ToastTone
    {
        FocusOn = 0,
        Restored = 1,
        Warning = 2
    }

    public sealed class CpuTopologyInfo
    {
        public bool IsHybridCpu { get; }
        public int PhysicalCoreCount { get; }
        public int LogicalProcessorCount { get; }
        public int PCoreCount { get; }
        public int ECoreCount { get; }
        public ulong AllCoresMask { get; }
        public ulong PCoreMask { get; }
        public ulong ECoreMask { get; }

        public CpuTopologyInfo(
            bool isHybridCpu,
            int physicalCoreCount,
            int logicalProcessorCount,
            int pCoreCount,
            int eCoreCount,
            ulong allCoresMask,
            ulong pCoreMask,
            ulong eCoreMask)
        {
            IsHybridCpu = isHybridCpu;
            PhysicalCoreCount = physicalCoreCount;
            LogicalProcessorCount = logicalProcessorCount;
            PCoreCount = pCoreCount;
            ECoreCount = eCoreCount;
            AllCoresMask = allCoresMask;
            PCoreMask = pCoreMask;
            ECoreMask = eCoreMask;
        }
    }

    public sealed class FocusedAppSnapshot
    {
        public string AppKey { get; }
        public string DisplayName { get; }
        public string ExePath { get; }
        public string MainWindowTitle { get; }
        public DateTime StartedAtUtc { get; }

        public FocusedAppSnapshot(
            string appKey,
            string displayName,
            string exePath,
            string mainWindowTitle,
            DateTime startedAtUtc)
        {
            AppKey = appKey;
            DisplayName = displayName;
            ExePath = exePath;
            MainWindowTitle = mainWindowTitle;
            StartedAtUtc = startedAtUtc;
        }
    }

    public sealed class ForegroundCandidateSnapshot
    {
        public string AppKey { get; }
        public string DisplayName { get; }
        public string ExePath { get; }
        public IntPtr Hwnd { get; }
        public bool CanFocus { get; }
        public string BlockReason { get; }

        public ForegroundCandidateSnapshot(
            string appKey,
            string displayName,
            string exePath,
            IntPtr hwnd,
            bool canFocus,
            string blockReason)
        {
            AppKey = appKey;
            DisplayName = displayName;
            ExePath = exePath;
            Hwnd = hwnd;
            CanFocus = canFocus;
            BlockReason = blockReason;
        }
    }

    public sealed class AppGroupSnapshot
    {
        public string AppKey { get; }
        public string DisplayName { get; }
        public string ExePath { get; }
        public AppCategory Category { get; }
        public int ProcessCount { get; }
        public long TotalWorkingSetBytes { get; }
        public AppOverridePolicy OverridePolicy { get; }
        public AppRuntimeState RuntimeState { get; }
        public bool CanFocus { get; }
        public bool CanModifyThrottle { get; }
        public bool HasAudioProtection { get; }
        public DateTime LastActiveUtc { get; }

        public AppGroupSnapshot(
            string appKey,
            string displayName,
            string exePath,
            AppCategory category,
            int processCount,
            long totalWorkingSetBytes,
            AppOverridePolicy overridePolicy,
            AppRuntimeState runtimeState,
            bool canFocus,
            bool canModifyThrottle,
            bool hasAudioProtection,
            DateTime lastActiveUtc)
        {
            AppKey = appKey;
            DisplayName = displayName;
            ExePath = exePath;
            Category = category;
            ProcessCount = processCount;
            TotalWorkingSetBytes = totalWorkingSetBytes;
            OverridePolicy = overridePolicy;
            RuntimeState = runtimeState;
            CanFocus = canFocus;
            CanModifyThrottle = canModifyThrottle;
            HasAudioProtection = hasAudioProtection;
            LastActiveUtc = lastActiveUtc;
        }
    }

    public sealed class SystemMemorySnapshot
    {
        public long TotalPhysicalBytes { get; }
        public long UsedPhysicalBytes { get; }
        public long SelfWorkingSetBytes { get; }

        public SystemMemorySnapshot(long totalPhysicalBytes, long usedPhysicalBytes, long selfWorkingSetBytes)
        {
            TotalPhysicalBytes = totalPhysicalBytes;
            UsedPhysicalBytes = usedPhysicalBytes;
            SelfWorkingSetBytes = selfWorkingSetBytes;
        }
    }

    public sealed class UserSettingsDto
    {
        public uint HotkeyModifiers { get; set; }
        public uint HotkeyVirtualKey { get; set; }
        public bool AutoCatchChildren { get; set; }
        public bool TrimOnFocus { get; set; }
        public bool ProtectAudio { get; set; }
        public bool ShowHudToast { get; set; }
        public bool StartWithWindows { get; set; }
        public bool HasPromptedStartup { get; set; }
        public bool UseSoftCpuSets { get; set; }
        public bool AutoRestoreOnFocusedExit { get; set; }

        public UserSettingsDto()
        {
            HotkeyModifiers = 0x0002u | 0x0001u; // MOD_CONTROL | MOD_ALT
            HotkeyVirtualKey = 0x46u;            // 'F'
            AutoCatchChildren = true;
            TrimOnFocus = false;
            ProtectAudio = true;
            ShowHudToast = true;
            StartWithWindows = false;
            HasPromptedStartup = false;
            UseSoftCpuSets = false;
            AutoRestoreOnFocusedExit = true;
        }

        public UserSettingsDto Clone()
        {
            return new UserSettingsDto
            {
                HotkeyModifiers = HotkeyModifiers,
                HotkeyVirtualKey = HotkeyVirtualKey,
                AutoCatchChildren = AutoCatchChildren,
                TrimOnFocus = TrimOnFocus,
                ProtectAudio = ProtectAudio,
                ShowHudToast = ShowHudToast,
                StartWithWindows = StartWithWindows,
                HasPromptedStartup = HasPromptedStartup,
                UseSoftCpuSets = UseSoftCpuSets,
                AutoRestoreOnFocusedExit = AutoRestoreOnFocusedExit
            };
        }

        public static string FormatHotkeyLabel(uint modifiers, uint vk)
        {
            var parts = new List<string>(4);
            if ((modifiers & 0x0002u) != 0) parts.Add("Ctrl");
            if ((modifiers & 0x0001u) != 0) parts.Add("Alt");
            if ((modifiers & 0x0004u) != 0) parts.Add("Shift");
            if ((modifiers & 0x0008u) != 0) parts.Add("Win");

            string keyName;
            if (vk >= 0x41u && vk <= 0x5Au) keyName = ((char)vk).ToString();
            else if (vk >= 0x30u && vk <= 0x39u) keyName = ((char)vk).ToString();
            else if (vk >= 0x70u && vk <= 0x87u) keyName = "F" + (vk - 0x6Fu);
            else if (vk == 0x20u) keyName = "Space";
            else if (vk == 0xC0u) keyName = "`";
            else keyName = "0x" + vk.ToString("X2");

            parts.Add(keyName);
            return string.Join("+", parts);
        }
    }

    public sealed class EngineStateSnapshot
    {
        public bool IsFocusActive { get; }
        public CpuTopologyInfo Topology { get; }
        public FocusedAppSnapshot FocusedApp { get; }
        public ForegroundCandidateSnapshot ForegroundCandidate { get; }
        public IReadOnlyList<AppGroupSnapshot> AppGroups { get; }
        public SystemMemorySnapshot Memory { get; }
        public int ParkedAppCount { get; }
        public int AudioProtectedCount { get; }
        public UserSettingsDto Settings { get; }

        public EngineStateSnapshot(
            bool isFocusActive,
            CpuTopologyInfo topology,
            FocusedAppSnapshot focusedApp,
            ForegroundCandidateSnapshot foregroundCandidate,
            IReadOnlyList<AppGroupSnapshot> appGroups,
            SystemMemorySnapshot memory,
            int parkedAppCount,
            int audioProtectedCount,
            UserSettingsDto settings)
        {
            IsFocusActive = isFocusActive;
            Topology = topology;
            FocusedApp = focusedApp;
            ForegroundCandidate = foregroundCandidate;
            AppGroups = appGroups;
            Memory = memory;
            ParkedAppCount = parkedAppCount;
            AudioProtectedCount = audioProtectedCount;
            Settings = settings;
        }
    }

    public sealed class HudToastPayload
    {
        public bool IsFocusActive { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public ToastTone Tone { get; }

        public HudToastPayload(bool isFocusActive, string title, string subtitle, ToastTone tone)
        {
            IsFocusActive = isFocusActive;
            Title = title;
            Subtitle = subtitle;
            Tone = tone;
        }
    }

    public sealed class TraySummaryDto
    {
        public bool IsFocusActive { get; }
        public string FocusedDisplayName { get; }
        public int ParkedAppCount { get; }
        public string HotkeyLabel { get; }
        public bool IsHybridCpu { get; }

        public TraySummaryDto(
            bool isFocusActive,
            string focusedDisplayName,
            int parkedAppCount,
            string hotkeyLabel,
            bool isHybridCpu)
        {
            IsFocusActive = isFocusActive;
            FocusedDisplayName = focusedDisplayName;
            ParkedAppCount = parkedAppCount;
            HotkeyLabel = hotkeyLabel;
            IsHybridCpu = isHybridCpu;
        }
    }

    public sealed class TrimResult
    {
        public bool Ok { get; }
        public long FreedBytes { get; }
        public string Error { get; }

        public TrimResult(bool ok, long freedBytes, string error)
        {
            Ok = ok;
            FreedBytes = freedBytes;
            Error = error;
        }
    }

    public sealed class SettingsApplyResult
    {
        public bool Ok { get; }
        public string HotkeyError { get; }

        public SettingsApplyResult(bool ok, string hotkeyError)
        {
            Ok = ok;
            HotkeyError = hotkeyError;
        }
    }

    public interface IFocusEngine : IDisposable
    {
        EngineStateSnapshot CurrentSnapshot { get; }

        event Action<HudToastPayload> FocusStateChanged;
        event Action<EngineStateSnapshot> SnapshotUpdated;
        event Action<TraySummaryDto> TrayStatusChanged;

        void Start(IntPtr messageWindowHwnd);
        void OnHotkeyPressed();
        void SetFlyoutVisible(bool visible);

        Task<bool> FocusForegroundCandidateAsync();
        Task<bool> FocusAppAsync(string appKey);
        Task RestoreAllAsync();
        Task SetAppOverrideAsync(string appKey, AppOverridePolicy policy);
        Task<TrimResult> TrimAppRamAsync(string appKey);
        Task RequestSnapshotRefreshAsync();
        Task<SettingsApplyResult> UpdateSettingsAsync(UserSettingsDto next);
        Task ShutdownAndRestoreAsync();
    }
}
