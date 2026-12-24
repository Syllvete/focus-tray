using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using FocusTray.Contracts;

namespace FocusTray.Core
{
    internal sealed class LiveProcessInfo
    {
        public uint Pid;
        public long CreationTime;
        public uint SessionId;
        public string ExePath;
        public string ProcessName;
        public string AppKey;
        public long WorkingSetBytes;
        public ProcessShieldKind StaticShield;
        public bool IsAudioService;
        public bool IsWasapiActive;
        public bool IsCommsOrMedia;
        public bool CanAccessSetInfo;
    }

    internal sealed class WindowScanEntry
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string Title;
        public int ZOrderRank;
    }

    internal static class ProcessScanner
    {
        public static uint[] EnumerateRawPids()
        {
            uint[] buffer = new uint[1024];
            uint bytesNeeded = 0;
            if (!NativeMethods.EnumProcesses(buffer, (uint)(buffer.Length * 4), out bytesNeeded))
                return Array.Empty<uint>();

            int count = (int)(bytesNeeded / 4);
            if (count >= buffer.Length)
            {
                buffer = new uint[4096];
                if (!NativeMethods.EnumProcesses(buffer, (uint)(buffer.Length * 4), out bytesNeeded))
                    return Array.Empty<uint>();
                count = (int)(bytesNeeded / 4);
            }

            var exact = new uint[count];
            Array.Copy(buffer, exact, count);
            return exact;
        }

        public static List<LiveProcessInfo> ScanLiveProcesses(uint selfPid, HashSet<uint> wasapiPids, bool inspectAudioCmdLine)
        {
            uint[] pids = EnumerateRawPids();
            var result = new List<LiveProcessInfo>(pids.Length);

            foreach (uint pid in pids)
            {
                if (pid == 0) continue;

                uint sessionId = 0;
                if (!NativeMethods.ProcessIdToSessionId(pid, out sessionId))
                    sessionId = 0;

                IntPtr hQL = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hQL == IntPtr.Zero)
                    continue;

                try
                {
                    long creationTime, exitTime, kernelTime, userTime;
                    if (!NativeMethods.GetProcessTimes(hQL, out creationTime, out exitTime, out kernelTime, out userTime))
                        creationTime = 0;

                    string exePath = ProcessProtector.TryQueryExePath(hQL);
                    string procName = ProcessProtector.NormalizeProcessName(exePath);
                    string appKey = ProcessProtector.ComputeAppKey(exePath, procName);
                    ProcessShieldKind staticShield = ProcessProtector.ClassifyStaticShield(pid, selfPid, sessionId, procName);

                    long ws = 0;
                    var pmc = new NativeMethods.PROCESS_MEMORY_COUNTERS();
                    pmc.cb = (uint)Marshal.SizeOf(typeof(NativeMethods.PROCESS_MEMORY_COUNTERS));
                    if (NativeMethods.GetProcessMemoryInfo(hQL, out pmc, pmc.cb))
                    {
                        ws = (long)pmc.WorkingSetSize.ToUInt64();
                    }

                    bool isAudioSvc = inspectAudioCmdLine &&
                                      staticShield == ProcessShieldKind.None &&
                                      ProcessProtector.IsAudioServiceProcess(hQL, procName);

                    bool isWasapi = wasapiPids != null && wasapiPids.Contains(pid);
                    bool isComms = ProcessProtector.IsCommsOrMediaApp(procName);

                    bool canSetInfo = false;
                    if (staticShield == ProcessShieldKind.None && pid != selfPid && sessionId != 0)
                    {
                        IntPtr hSI = NativeMethods.OpenProcess(NativeMethods.PROCESS_SET_INFORMATION, false, pid);
                        if (hSI != IntPtr.Zero)
                        {
                            canSetInfo = true;
                            NativeMethods.CloseHandle(hSI);
                        }
                    }

                    result.Add(new LiveProcessInfo
                    {
                        Pid = pid,
                        CreationTime = creationTime,
                        SessionId = sessionId,
                        ExePath = exePath,
                        ProcessName = procName,
                        AppKey = appKey,
                        WorkingSetBytes = ws,
                        StaticShield = staticShield,
                        IsAudioService = isAudioSvc,
                        IsWasapiActive = isWasapi,
                        IsCommsOrMedia = isComms,
                        CanAccessSetInfo = canSetInfo
                    });
                }
                finally
                {
                    NativeMethods.CloseHandle(hQL);
                }
            }

            return result;
        }

        public static List<WindowScanEntry> ScanVisibleWindows()
        {
            var entries = new List<WindowScanEntry>();
            IntPtr hwnd = NativeMethods.GetTopWindow(IntPtr.Zero);
            int rank = 0;

            while (hwnd != IntPtr.Zero && rank < 500)
            {
                if (NativeMethods.IsWindowVisible(hwnd))
                {
                    int len = NativeMethods.GetWindowTextLengthW(hwnd);
                    if (len > 0)
                    {
                        uint pid = ProcessProtector.ResolveWindowAppPid(hwnd);
                        if (pid != 0)
                        {
                            var sb = new StringBuilder(len + 1);
                            NativeMethods.GetWindowTextW(hwnd, sb, sb.Capacity);
                            entries.Add(new WindowScanEntry
                            {
                                Hwnd = hwnd,
                                Pid = pid,
                                Title = sb.ToString(),
                                ZOrderRank = rank
                            });
                        }
                    }
                }
                hwnd = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDNEXT);
                rank++;
            }

            return entries;
        }

        public static SystemMemorySnapshot ReadSystemMemory(long selfWs)
        {
            var mem = new NativeMethods.MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));
            if (NativeMethods.GlobalMemoryStatusEx(ref mem))
            {
                long total = (long)mem.ullTotalPhys;
                long used = (long)(mem.ullTotalPhys - mem.ullAvailPhys);
                return new SystemMemorySnapshot(total, used, selfWs);
            }
            return new SystemMemorySnapshot(0, 0, selfWs);
        }
    }
}
