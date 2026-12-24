using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;
using FocusTray.Contracts;

namespace FocusTray.Core
{
    [DataContract]
    public sealed class PersistedOverrideEntry
    {
        [DataMember] public string AppKey { get; set; }
        [DataMember] public int Policy { get; set; }
    }

    [DataContract]
    public sealed class PersistedSettingsFile
    {
        [DataMember] public uint HotkeyModifiers { get; set; }
        [DataMember] public uint HotkeyVirtualKey { get; set; }
        [DataMember] public bool AutoCatchChildren { get; set; }
        [DataMember] public bool TrimOnFocus { get; set; }
        [DataMember] public bool ProtectAudio { get; set; }
        [DataMember] public bool ShowHudToast { get; set; }
        [DataMember] public bool StartWithWindows { get; set; }
        [DataMember] public bool HasPromptedStartup { get; set; }
        [DataMember] public bool UseSoftCpuSets { get; set; }
        [DataMember] public bool AutoRestoreOnFocusedExit { get; set; }
        [DataMember] public List<PersistedOverrideEntry> Overrides { get; set; }
    }

    [DataContract]
    public sealed class PersistedProcessRecord
    {
        [DataMember] public uint Pid { get; set; }
        [DataMember] public long CreationTimeFileTime { get; set; }
        [DataMember] public string ExePath { get; set; }
        [DataMember] public ulong OriginalAffinity { get; set; }
        [DataMember] public uint OriginalPriority { get; set; }
        [DataMember] public bool AppliedAffinity { get; set; }
        [DataMember] public bool AppliedCpuSets { get; set; }
        [DataMember] public bool AppliedPriority { get; set; }
        [DataMember] public bool AppliedEcoQoS { get; set; }
    }

    [DataContract]
    public sealed class ActiveStateFile
    {
        [DataMember] public long BootTimeFileTime { get; set; }
        [DataMember] public string FocusedAppKey { get; set; }
        [DataMember] public List<PersistedProcessRecord> ModifiedProcesses { get; set; }
    }

    public static class StatePersistence
    {
        private const string RunKeyPath = @"SOFTWARE\Microsoft\CurrentVersion\Run";
        private const string RunValueName = "FocusTray";

        public static string GetAppDataDir()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "FocusTray");
        }

        public static string GetSettingsPath()
        {
            return Path.Combine(GetAppDataDir(), "settings.json");
        }

        public static string GetActiveStatePath()
        {
            return Path.Combine(GetAppDataDir(), "active-state.json");
        }

        public static long GetKernelBootTimeFileTime()
        {
            int size = Marshal.SizeOf(typeof(NativeMethods.SYSTEM_TIMEOFDAY_INFORMATION));
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                uint retLen = 0;
                int status = NativeMethods.NtQuerySystemInformation(
                    NativeMethods.SystemTimeOfDayInformation,
                    buf,
                    (uint)size,
                    out retLen);

                if (status == 0)
                {
                    var info = (NativeMethods.SYSTEM_TIMEOFDAY_INFORMATION)Marshal.PtrToStructure(
                        buf,
                        typeof(NativeMethods.SYSTEM_TIMEOFDAY_INFORMATION));
                    return info.BootTime;
                }
            }
            catch
            {
                // Fallback only if NtQuerySystemInformation is blocked
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            return 0;
        }

        public static void LoadSettings(out UserSettingsDto settings, out Dictionary<string, AppOverridePolicy> overrides)
        {
            settings = new UserSettingsDto();
            overrides = new Dictionary<string, AppOverridePolicy>(StringComparer.OrdinalIgnoreCase);

            string path = GetSettingsPath();
            if (!File.Exists(path)) return;

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                var ser = new DataContractJsonSerializer(typeof(PersistedSettingsFile));
                using (var ms = new MemoryStream(bytes))
                {
                    var data = ser.ReadObject(ms) as PersistedSettingsFile;
                    if (data == null) return;

                    settings.HotkeyModifiers = data.HotkeyModifiers;
                    settings.HotkeyVirtualKey = data.HotkeyVirtualKey != 0 ? data.HotkeyVirtualKey : 0x46u;
                    settings.AutoCatchChildren = data.AutoCatchChildren;
                    settings.TrimOnFocus = data.TrimOnFocus;
                    settings.ProtectAudio = data.ProtectAudio;
                    settings.ShowHudToast = data.ShowHudToast;
                    settings.StartWithWindows = data.StartWithWindows;
                    settings.HasPromptedStartup = data.HasPromptedStartup || data.StartWithWindows;
                    settings.UseSoftCpuSets = data.UseSoftCpuSets;
                    settings.AutoRestoreOnFocusedExit = data.AutoRestoreOnFocusedExit;

                    if (data.Overrides != null)
                    {
                        foreach (var o in data.Overrides)
                        {
                            if (o != null && !string.IsNullOrWhiteSpace(o.AppKey) &&
                                Enum.IsDefined(typeof(AppOverridePolicy), o.Policy))
                            {
                                overrides[o.AppKey] = (AppOverridePolicy)o.Policy;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Corrupted settings file falls back cleanly to defaults
            }
        }

        public static void SaveSettings(UserSettingsDto settings, IDictionary<string, AppOverridePolicy> overrides)
        {
            try
            {
                var dto = new PersistedSettingsFile
                {
                    HotkeyModifiers = settings.HotkeyModifiers,
                    HotkeyVirtualKey = settings.HotkeyVirtualKey,
                    AutoCatchChildren = settings.AutoCatchChildren,
                    TrimOnFocus = settings.TrimOnFocus,
                    ProtectAudio = settings.ProtectAudio,
                    ShowHudToast = settings.ShowHudToast,
                    StartWithWindows = settings.StartWithWindows,
                    HasPromptedStartup = settings.HasPromptedStartup,
                    UseSoftCpuSets = settings.UseSoftCpuSets,
                    AutoRestoreOnFocusedExit = settings.AutoRestoreOnFocusedExit,
                    Overrides = new List<PersistedOverrideEntry>()
                };

                if (overrides != null)
                {
                    foreach (var kv in overrides)
                    {
                        if (kv.Value != AppOverridePolicy.Auto)
                        {
                            dto.Overrides.Add(new PersistedOverrideEntry
                            {
                                AppKey = kv.Key,
                                Policy = (int)kv.Value
                            });
                        }
                    }
                }

                WriteJsonAtomic(GetSettingsPath(), dto, typeof(PersistedSettingsFile));
            }
            catch
            {
                // Best-effort settings save
            }
        }

        public static ActiveStateFile LoadActiveState()
        {
            string path = GetActiveStatePath();
            if (!File.Exists(path)) return null;

            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                var ser = new DataContractJsonSerializer(typeof(ActiveStateFile));
                using (var ms = new MemoryStream(bytes))
                {
                    return ser.ReadObject(ms) as ActiveStateFile;
                }
            }
            catch
            {
                return null;
            }
        }

        public static void SaveActiveState(ActiveStateFile state)
        {
            try
            {
                WriteJsonAtomic(GetActiveStatePath(), state, typeof(ActiveStateFile));
            }
            catch
            {
                // Best-effort state persistence
            }
        }

        public static void DeleteActiveState()
        {
            try
            {
                string path = GetActiveStatePath();
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        public static void ApplyStartupRegistry(bool enable, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
                {
                    if (key == null) return;
                    if (enable && !string.IsNullOrWhiteSpace(exePath))
                    {
                        key.SetValue(RunValueName, "\"" + exePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                            key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
                // Non-fatal if Run key is restricted
            }
        }

        private static void WriteJsonAtomic(string targetPath, object obj, Type type)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string tmpPath = targetPath + ".tmp";
            var ser = new DataContractJsonSerializer(type);
            using (var ms = new MemoryStream())
            {
                ser.WriteObject(ms, obj);
                File.WriteAllBytes(tmpPath, ms.ToArray());
            }

            if (File.Exists(targetPath))
            {
                File.Replace(tmpPath, targetPath, null, true);
            }
            else
            {
                File.Move(tmpPath, targetPath);
            }
        }
    }
}
