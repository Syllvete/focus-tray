using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FocusTray.Core
{
    public enum ProcessShieldKind
    {
        None = 0,
        ShellOrSystem = 1,   // Cannot focus, cannot throttle
        OemOrAudioDaemon = 2,// Cannot focus, cannot throttle
        AntiCheatGame = 3,   // Can focus, CANNOT throttle
        AudioPipeline = 4    // AudioService or active WASAPI stream
    }

    public static class ProcessProtector
    {
        private static readonly HashSet<string> ShellAndSystemNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "dwm", "csrss", "lsass", "winlogon", "services", "smss", "svchost",
            "sihost", "ctfmon", "conhost", "runtimebroker", "searchhost", "startmenuexperiencehost",
            "shellexperiencehost", "shellhost", "textinputhost", "tabtip", "applicationframehost",
            "systemsettings", "taskmgr", "audiodg", "gamebar", "xboxgamebarwidgets", "focustray",
            "securityhealthsystray", "securityhealthservice", "lockapp", "pickerhost",
            "credentialuibroker", "consent", "dllhost", "wmiprvse", "msmpeng", "nissrv",
            "smartscreen", "fontdrvhost", "dashost", "spoolsv", "taskhostw", "userinit",
            "werfault", "wermgr", "searchindexer", "searchprotocolhost", "searchfilterhost",
            "registry", "memcompression", "secure system", "idle", "system"
        };

        private static readonly HashSet<string> OemAndAudioDaemonNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Common OEM companion services and audio driver daemons
            "hwmdccenter", "hwmdcui", "hwdistributedmainservice", "osd_daemon",
            "messagecenterui", "mbamessagecenter", "hiviewservice", "dfssearchservice",
            "senaryaudioapp", "senaryaudioapp.svc", "intelaudioservice", "intelgraphicssoftware",
            "translucenttb", "discordsystemhelper", "esrv", "esrv_svc",
            "rtkauduservice64", "nahimicservice", "wavessvc64", "dolbydax2api"
        };

        private static readonly HashSet<string> AntiCheatGameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "robloxplayerbeta", "robloxstudiobeta", "robloxcrashhandler", "robloxplayerlauncher",
            "easyanticheat", "easyanticheat_eos", "beservice", "vgc", "vgtray",
            "valorant-win64-shipping", "fortniteclient-win64-shipping"
        };

        private static readonly HashSet<string> CommsAndMediaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "discord", "vesktop", "youtube-music", "youtube music", "youtubemusic",
            "spotify", "tidal", "applemusic", "foobar2000", "vlc", "fl64", "fl", "obs64", "obs32"
        };

        private static readonly HashSet<string> ChromiumCommandLineInspectNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "discord", "vesktop", "youtube-music", "youtube music", "youtubemusic",
            "spotify", "msedge", "chrome", "brave", "vivaldi", "opera",
            "antigravity", "code", "slack", "teams", "ms-teams", "msedgewebview2",
            "ffmpeg"
        };

        public static string NormalizeProcessName(string exePathOrName)
        {
            if (string.IsNullOrWhiteSpace(exePathOrName)) return string.Empty;
            string name = Path.GetFileNameWithoutExtension(exePathOrName.Trim());
            return name ?? string.Empty;
        }

        public static string ComputeAppKey(string exePath, string fallbackName)
        {
            if (!string.IsNullOrWhiteSpace(exePath))
                return exePath.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(fallbackName))
                return "name:" + NormalizeProcessName(fallbackName).ToLowerInvariant();
            return "unknown";
        }

        public static string GetFriendlyDisplayName(string exePath, string fallbackName)
        {
            string baseName = NormalizeProcessName(!string.IsNullOrWhiteSpace(exePath) ? exePath : fallbackName);
            if (string.IsNullOrEmpty(baseName)) return "Unknown App";

            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(info.ProductName) && info.ProductName.Length <= 42)
                    {
                        string p = info.ProductName.Trim();
                        if (!p.Equals("Microsoft® Windows® Operating System", StringComparison.OrdinalIgnoreCase) &&
                            !p.Equals("Microsoft Windows Operating System", StringComparison.OrdinalIgnoreCase))
                        {
                            return p;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(info.FileDescription) && info.FileDescription.Length <= 42)
                    {
                        return info.FileDescription.Trim();
                    }
                }
                catch
                {
                    // Ignore version info read errors for protected/transient files
                }
            }

            if (baseName.Equals("msedge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
            if (baseName.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase)) return "Roblox";
            if (baseName.Equals("RobloxStudioBeta", StringComparison.OrdinalIgnoreCase)) return "Roblox Studio";
            if (baseName.Equals("FL64", StringComparison.OrdinalIgnoreCase)) return "FL Studio";
            if (baseName.Equals("obs64", StringComparison.OrdinalIgnoreCase)) return "OBS Studio";
            return baseName;
        }

        public static ProcessShieldKind ClassifyStaticShield(uint pid, uint selfPid, uint sessionId, string processName)
        {
            if (pid <= 4 || pid == selfPid || sessionId == 0)
                return ProcessShieldKind.ShellOrSystem;

            string norm = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(norm))
                return ProcessShieldKind.ShellOrSystem;

            if (ShellAndSystemNames.Contains(norm))
                return ProcessShieldKind.ShellOrSystem;

            if (OemAndAudioDaemonNames.Contains(norm))
                return ProcessShieldKind.OemOrAudioDaemon;

            if (AntiCheatGameNames.Contains(norm))
                return ProcessShieldKind.AntiCheatGame;

            return ProcessShieldKind.None;
        }

        public static bool IsCommsOrMediaApp(string processName)
        {
            string norm = NormalizeProcessName(processName);
            return !string.IsNullOrEmpty(norm) && CommsAndMediaNames.Contains(norm);
        }

        public static bool ShouldInspectAudioCommandLine(string processName)
        {
            string norm = NormalizeProcessName(processName);
            return !string.IsNullOrEmpty(norm) && ChromiumCommandLineInspectNames.Contains(norm);
        }

        public static bool IsAudioServiceProcess(IntPtr hQueryLimited, string processName)
        {
            string norm = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(norm))
                return false;

            // Protect audio streaming encoders/demuxers
            if (norm.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase))
                return true;

            if (hQueryLimited == IntPtr.Zero || !ShouldInspectAudioCommandLine(norm))
                return false;

            string cmdLine = QueryCommandLine(hQueryLimited);
            if (string.IsNullOrEmpty(cmdLine)) return false;

            return cmdLine.IndexOf("audio.mojom.AudioService", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cmdLine.IndexOf("--utility-sub-type=audio", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string QueryCommandLine(IntPtr hQueryLimited)
        {
            if (hQueryLimited == IntPtr.Zero) return null;

            uint retLen = 0;
            int bufSize = 8192;
            IntPtr buf = Marshal.AllocHGlobal(bufSize);
            try
            {
                int status = NativeMethods.NtQueryInformationProcess(
                    hQueryLimited,
                    NativeMethods.ProcessCommandLineInformation,
                    buf,
                    (uint)bufSize,
                    out retLen);

                if (status != 0 && retLen > bufSize && retLen <= 65536)
                {
                    Marshal.FreeHGlobal(buf);
                    bufSize = (int)retLen;
                    buf = Marshal.AllocHGlobal(bufSize);
                    status = NativeMethods.NtQueryInformationProcess(
                        hQueryLimited,
                        NativeMethods.ProcessCommandLineInformation,
                        buf,
                        (uint)bufSize,
                        out retLen);
                }

                if (status == 0)
                {
                    var us = (NativeMethods.UNICODE_STRING)Marshal.PtrToStructure(buf, typeof(NativeMethods.UNICODE_STRING));
                    if (us.Buffer != IntPtr.Zero && us.Length > 0)
                    {
                        return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
                    }
                }
            }
            catch
            {
                // Best-effort
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            return null;
        }

        public static uint ResolveWindowAppPid(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;

            uint topPid = 0;
            NativeMethods.GetWindowThreadProcessId(hwnd, out topPid);
            if (topPid == 0) return 0;

            string exeName = TryQueryExePath(topPid);
            string norm = NormalizeProcessName(exeName);
            if (!norm.Equals("applicationframehost", StringComparison.OrdinalIgnoreCase))
                return topPid;

            // UWP / Microsoft Store apps host a CoreWindow owned by the real app inside ApplicationFrameHost
            uint resolvedChildPid = 0;
            NativeMethods.EnumChildWindows(hwnd, (childHwnd, lParam) =>
            {
                uint cPid = 0;
                NativeMethods.GetWindowThreadProcessId(childHwnd, out cPid);
                if (cPid != 0 && cPid != topPid)
                {
                    resolvedChildPid = cPid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return resolvedChildPid != 0 ? resolvedChildPid : topPid;
        }

        public static HashSet<uint> GetActiveWasapiAudioPids()
        {
            var activePids = new HashSet<uint>();
            NativeMethods.IMMDeviceEnumerator enumerator = null;
            NativeMethods.IMMDeviceCollection devices = null;

            try
            {
                Type enumType = Type.GetTypeFromCLSID(NativeMethods.CLSID_MMDeviceEnumerator);
                if (enumType == null) return activePids;

                enumerator = Activator.CreateInstance(enumType) as NativeMethods.IMMDeviceEnumerator;
                if (enumerator == null) return activePids;

                // eRender = 0, DEVICE_STATE_ACTIVE = 0x1
                if (enumerator.EnumAudioEndpoints(0, 0x1u, out devices) != 0 || devices == null)
                    return activePids;

                uint devCount = 0;
                if (devices.GetCount(out devCount) != 0) return activePids;

                Guid mgrIid = NativeMethods.IID_IAudioSessionManager2;
                for (uint i = 0; i < devCount; i++)
                {
                    NativeMethods.IMMDevice device = null;
                    NativeMethods.IAudioSessionManager2 mgr = null;
                    NativeMethods.IAudioSessionEnumerator sessionEnum = null;
                    try
                    {
                        if (devices.Item(i, out device) != 0 || device == null) continue;

                        object mgrObj;
                        // CLSCTX_ALL = 23
                        if (device.Activate(ref mgrIid, 23u, IntPtr.Zero, out mgrObj) != 0) continue;
                        mgr = mgrObj as NativeMethods.IAudioSessionManager2;
                        if (mgr == null) continue;

                        if (mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null) continue;

                        int sessionCount = 0;
                        if (sessionEnum.GetCount(out sessionCount) != 0) continue;

                        for (int s = 0; s < sessionCount; s++)
                        {
                            NativeMethods.IAudioSessionControl ctrl = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out ctrl) != 0 || ctrl == null) continue;
                                int state = 0;
                                if (ctrl.GetState(out state) == 0 && state == 1) // AudioSessionStateActive
                                {
                                    var ctrl2 = ctrl as NativeMethods.IAudioSessionControl2;
                                    if (ctrl2 != null)
                                    {
                                        uint pid = 0;
                                        if (ctrl2.GetProcessId(out pid) == 0 && pid != 0)
                                        {
                                            activePids.Add(pid);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                if (ctrl != null) Marshal.ReleaseComObject(ctrl);
                            }
                        }
                    }
                    finally
                    {
                        if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
                        if (mgr != null) Marshal.ReleaseComObject(mgr);
                        if (device != null) Marshal.ReleaseComObject(device);
                    }
                }
            }
            catch
            {
                // Best-effort: audio endpoint may be unavailable during RDP/sleep transitions
            }
            finally
            {
                if (devices != null) Marshal.ReleaseComObject(devices);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }

            return activePids;
        }

        public static string TryQueryExePath(uint pid)
        {
            IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                return TryQueryExePath(h);
            }
            finally
            {
                NativeMethods.CloseHandle(h);
            }
        }

        public static string TryQueryExePath(IntPtr hQueryLimited)
        {
            if (hQueryLimited == IntPtr.Zero) return null;
            var sb = new StringBuilder(512);
            uint size = (uint)sb.Capacity;
            if (NativeMethods.QueryFullProcessImageNameW(hQueryLimited, 0, sb, ref size))
            {
                return sb.ToString();
            }
            return null;
        }
    }
}
