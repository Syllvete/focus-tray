using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using FocusTray.Contracts;
using FocusTray.Core;

namespace FocusTrayTests
{
    public static class CoreVerify
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint PROCESS_SET_INFORMATION = 0x0200;
        private const uint NORMAL_PRIORITY_CLASS = 0x00000020;
        private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

        private static int _checks;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessAffinityMask(IntPtr hProcess, out UIntPtr lpProcessAffinityMask, out UIntPtr lpSystemAffinityMask);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessAffinityMask(IntPtr hProcess, UIntPtr dwProcessAffinityMask);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetPriorityClass(IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessDefaultCpuSets(IntPtr Process, uint[] CpuSetIds, uint CpuSetIdCount, out uint RequiredIdCount);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long creation, out long exit, out long kernel, out long user);

        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException("Check failed: " + message);
            }
            _checks++;
            Console.WriteLine("  ok  " + message);
        }

        private static void ReadProcState(int pid, out ulong affinity, out uint priority, out uint cpuSetCount)
        {
            affinity = 0;
            priority = 0;
            cpuSetCount = 0;

            IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION, false, pid);
            if (h == IntPtr.Zero) h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
            {
                throw new InvalidOperationException("OpenProcess failed for pid " + pid + " (err " + Marshal.GetLastWin32Error() + ")");
            }

            try
            {
                UIntPtr procAff, sysAff;
                if (GetProcessAffinityMask(h, out procAff, out sysAff))
                {
                    affinity = procAff.ToUInt64();
                }

                priority = GetPriorityClass(h);

                uint required = 0;
                uint[] ids = new uint[64];
                if (GetProcessDefaultCpuSets(h, ids, (uint)ids.Length, out required))
                {
                    cpuSetCount = required;
                }
            }
            finally
            {
                CloseHandle(h);
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Usage: CoreVerify.exe <workerA.exe> <workerB.exe>");
                return 2;
            }

            string workerAPath = Path.GetFullPath(args[0]);
            string workerBPath = Path.GetFullPath(args[1]);
            string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FocusTray");
            string activeStatePath = Path.Combine(appDataDir, "active-state.json");

            var msgForm = new Form { ShowInTaskbar = false, Width = 1, Height = 1 };
            IntPtr msgHwnd = msgForm.Handle;
            SynchronizationContext.SetSynchronizationContext(null);

            Process procA = null;
            Process procB = null;
            int childPid = 0;

            try
            {
                CpuTopologyResult topo = CpuTopologyDetector.Detect();
                bool hybrid = topo.Info.IsHybridCpu;
                ulong allMask = topo.Info.AllCoresMask;
                ulong bgMask = hybrid ? topo.Info.ECoreMask : allMask;
                uint expectedCpuSets = (uint)topo.ECoreCpuSetIds.Length;

                Check(topo.Info.PhysicalCoreCount >= 1 && topo.Info.LogicalProcessorCount >= 1,
                    "topology: " + topo.Info.PhysicalCoreCount + " cores / " + topo.Info.LogicalProcessorCount + " LPs (hybrid=" + hybrid + ")");
                Check(allMask != 0UL, "all-cores mask non-zero");
                if (hybrid)
                {
                    Check(topo.Info.PCoreCount > 0 && topo.Info.ECoreCount > 0, "hybrid P/E core counts positive");
                    Check((topo.Info.PCoreMask & topo.Info.ECoreMask) == 0UL, "P-core and E-core masks disjoint");
                    Check(expectedCpuSets > 0, "E-core CPU set IDs detected (" + expectedCpuSets + ")");
                }

                procA = Process.Start(new ProcessStartInfo
                {
                    FileName = workerAPath,
                    Arguments = "--sleep",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                procB = Process.Start(new ProcessStartInfo
                {
                    FileName = workerBPath,
                    Arguments = "--spawn-child",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                });

                string line = procB.StandardOutput.ReadLine();
                if (line != null && line.StartsWith("CHILD_PID="))
                {
                    childPid = int.Parse(line.Substring("CHILD_PID=".Length));
                }
                Check(childPid > 0, "spawned child worker (pid " + childPid + ")");

                var explorerProcs = Process.GetProcessesByName("explorer");
                ulong expAffBefore = 0;
                uint expPrioBefore = 0;
                uint expCpuSetsBefore = 0;
                if (explorerProcs.Length > 0)
                {
                    ReadProcState(explorerProcs[0].Id, out expAffBefore, out expPrioBefore, out expCpuSetsBefore);
                }

                var engine = new FocusEngine();
                engine.Start(msgHwnd);

                var s = engine.CurrentSnapshot.Settings.Clone();
                s.UseSoftCpuSets = false;
                s.AutoCatchChildren = true;
                s.ShowHudToast = false;
                s.StartWithWindows = false;
                engine.UpdateSettingsAsync(s).GetAwaiter().GetResult();

                Check(engine.FocusAppAsync(workerAPath).GetAwaiter().GetResult(), "focus target worker");

                ulong affA, affB, affChild;
                uint prioA, prioB, prioChild;
                uint csA, csB, csChild;

                ReadProcState(procA.Id, out affA, out prioA, out csA);
                ReadProcState(procB.Id, out affB, out prioB, out csB);
                Check(affA == allMask && prioA == NORMAL_PRIORITY_CLASS, "focused worker untouched");
                Check(affB == bgMask && prioB == BELOW_NORMAL_PRIORITY_CLASS, "background worker constrained");

                if (explorerProcs.Length > 0)
                {
                    ulong expAffAfter;
                    uint expPrioAfter, expCsAfter;
                    ReadProcState(explorerProcs[0].Id, out expAffAfter, out expPrioAfter, out expCsAfter);
                    Check(expAffAfter == expAffBefore && expPrioAfter == expPrioBefore, "explorer.exe untouched");
                }

                var spawnedAfter = Process.Start(new ProcessStartInfo
                {
                    FileName = workerBPath,
                    Arguments = "--sleep",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                try
                {
                    bool caught = false;
                    for (int i = 0; i < 15; i++)
                    {
                        Thread.Sleep(250);
                        ReadProcState(spawnedAfter.Id, out affChild, out prioChild, out csChild);
                        if (affChild == bgMask && prioChild == BELOW_NORMAL_PRIORITY_CLASS)
                        {
                            caught = true;
                            break;
                        }
                    }
                    Check(caught, "watcher catches child process spawned during focus");
                }
                finally
                {
                    try { if (!spawnedAfter.HasExited) spawnedAfter.Kill(); } catch { }
                    spawnedAfter.Dispose();
                }

                Thread.Sleep(650);
                Check(File.Exists(activeStatePath), "active-state.json written during focus");

                engine.RestoreAllAsync().GetAwaiter().GetResult();
                Check(!File.Exists(activeStatePath), "active-state.json removed on restore");

                ReadProcState(procB.Id, out affB, out prioB, out csB);
                Check(affB == allMask && prioB == NORMAL_PRIORITY_CLASS, "background worker restored");

                if (hybrid && expectedCpuSets > 0)
                {
                    s = engine.CurrentSnapshot.Settings.Clone();
                    s.UseSoftCpuSets = true;
                    engine.UpdateSettingsAsync(s).GetAwaiter().GetResult();
                    engine.FocusAppAsync(workerAPath).GetAwaiter().GetResult();
                    ReadProcState(procB.Id, out affB, out prioB, out csB);
                    Check(affB == allMask && csB == expectedCpuSets && prioB == BELOW_NORMAL_PRIORITY_CLASS,
                        "soft CPU sets applied without masking affinity");
                }

                TrimResult tr = engine.TrimAppRamAsync(workerBPath).GetAwaiter().GetResult();
                Check(tr.Ok, "working-set trim succeeded");

                engine.ShutdownAndRestoreAsync().GetAwaiter().GetResult();
                engine.Dispose();

                ReadProcState(procB.Id, out affB, out prioB, out csB);
                Check(affB == allMask && prioB == NORMAL_PRIORITY_CLASS && csB == 0, "shutdown restored CPU sets and priority");

                // Crash recovery: valid record should restore, mismatched CreationTime must be skipped
                IntPtr hB = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, procB.Id);
                SetProcessAffinityMask(hB, new UIntPtr(bgMask));
                SetPriorityClass(hB, BELOW_NORMAL_PRIORITY_CLASS);
                long createB, ex, ke, us;
                GetProcessTimes(hB, out createB, out ex, out ke, out us);
                CloseHandle(hB);

                IntPtr hA = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, procA.Id);
                long createA;
                GetProcessTimes(hA, out createA, out ex, out ke, out us);
                CloseHandle(hA);

                long bootTime = StatePersistence.GetKernelBootTimeFileTime();
                Directory.CreateDirectory(appDataDir);
                string escapedA = workerAPath.Replace("\\", "\\\\");
                string escapedB = workerBPath.Replace("\\", "\\\\");
                string crashJson = "{\"BootTimeFileTime\":" + bootTime +
                    ",\"FocusedAppKey\":\"" + escapedA + "\"" +
                    ",\"ModifiedProcesses\":[" +
                    "{\"Pid\":" + procB.Id + ",\"CreationTimeFileTime\":" + createB + ",\"ExePath\":\"" + escapedB + "\",\"AppKey\":\"" + escapedB + "\",\"OriginalAffinity\":" + allMask + ",\"OriginalPriority\":" + NORMAL_PRIORITY_CLASS + ",\"AppliedAffinity\":true,\"AppliedCpuSets\":false,\"AppliedPriority\":true,\"AppliedEcoQoS\":false}," +
                    "{\"Pid\":" + procA.Id + ",\"CreationTimeFileTime\":" + (createA + 999999) + ",\"ExePath\":\"" + escapedA + "\",\"AppKey\":\"" + escapedA + "\",\"OriginalAffinity\":1,\"OriginalPriority\":" + BELOW_NORMAL_PRIORITY_CLASS + ",\"AppliedAffinity\":true,\"AppliedCpuSets\":false,\"AppliedPriority\":true,\"AppliedEcoQoS\":false}" +
                    "]}";
                File.WriteAllText(activeStatePath, crashJson);

                var recoveryEngine = new FocusEngine();
                recoveryEngine.Start(msgHwnd);

                ReadProcState(procB.Id, out affB, out prioB, out csB);
                ReadProcState(procA.Id, out affA, out prioA, out csA);
                Check(affB == allMask && prioB == NORMAL_PRIORITY_CLASS, "crash recovery restored matching process");
                Check(affA == allMask && prioA == NORMAL_PRIORITY_CLASS, "crash recovery skipped mismatched CreationTime");
                Check(!File.Exists(activeStatePath), "crash recovery cleared active-state.json");

                recoveryEngine.ShutdownAndRestoreAsync().GetAwaiter().GetResult();
                recoveryEngine.Dispose();

                using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    object val = runKey == null ? null : runKey.GetValue("FocusTray");
                    Check(val == null, "no startup Run key written when disabled");
                }

                Console.WriteLine("Passed (" + _checks + " checks).");
                return 0;
            }
            finally
            {
                if (childPid > 0)
                {
                    try { Process.GetProcessById(childPid).Kill(); } catch { }
                }
                if (procA != null) { try { if (!procA.HasExited) procA.Kill(); } catch { } procA.Dispose(); }
                if (procB != null) { try { if (!procB.HasExited) procB.Kill(); } catch { } procB.Dispose(); }
                msgForm.Dispose();
            }
        }
    }
}
