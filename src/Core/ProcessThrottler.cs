using System;
using System.Runtime.InteropServices;

namespace FocusTray.Core
{
    internal sealed class ModifiedPidState
    {
        public uint Pid;
        public long CreationTimeFileTime;
        public string ExePath;
        public string AppKey;
        public ulong OriginalAffinity;
        public uint OriginalPriority;
        public bool AppliedAffinity;
        public bool AppliedCpuSets;
        public bool AppliedPriority;
        public bool AppliedEcoQoS;
    }

    internal static class ProcessThrottler
    {
        private static readonly uint PowerThrottlingSize =
            (uint)Marshal.SizeOf(typeof(NativeMethods.PROCESS_POWER_THROTTLING_STATE));

        public static bool ApplyConstraint(
            CpuTopologyResult topology,
            LiveProcessInfo p,
            ModifiedPidState existing,
            bool useSoftCpuSets,
            bool applyAffinity,
            bool belowNormal,
            bool ecoQoS,
            bool trimRam,
            out ModifiedPidState updated)
        {
            updated = null;
            uint access = NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION;
            if (trimRam) access |= NativeMethods.PROCESS_SET_QUOTA;

            IntPtr h = NativeMethods.OpenProcess(access, false, p.Pid);
            if (h == IntPtr.Zero) return false;

            try
            {
                ModifiedPidState tracked = existing;
                if (tracked == null || tracked.CreationTimeFileTime != p.CreationTime)
                {
                    UIntPtr origAff, sysAff;
                    ulong origAffVal = topology.Info.AllCoresMask;
                    if (NativeMethods.GetProcessAffinityMask(h, out origAff, out sysAff))
                        origAffVal = origAff.ToUInt64();

                    uint origPrio = NativeMethods.GetPriorityClass(h);
                    if (origPrio == 0) origPrio = NativeMethods.NORMAL_PRIORITY_CLASS;

                    tracked = new ModifiedPidState
                    {
                        Pid = p.Pid,
                        CreationTimeFileTime = p.CreationTime,
                        ExePath = p.ExePath ?? string.Empty,
                        AppKey = p.AppKey,
                        OriginalAffinity = origAffVal,
                        OriginalPriority = origPrio
                    };
                }

                bool touched = false;

                if (applyAffinity && topology.Info.IsHybridCpu)
                {
                    if (NativeMethods.SetProcessAffinityMask(h, (UIntPtr)topology.Info.ECoreMask))
                    {
                        tracked.AppliedAffinity = true;
                        touched = true;
                    }
                }
                else if (useSoftCpuSets && topology.Info.IsHybridCpu && topology.ECoreCpuSetIds.Length > 0)
                {
                    if (NativeMethods.SetProcessDefaultCpuSets(h, topology.ECoreCpuSetIds, (uint)topology.ECoreCpuSetIds.Length))
                    {
                        tracked.AppliedCpuSets = true;
                        touched = true;
                    }
                }

                if (belowNormal)
                {
                    if (NativeMethods.SetPriorityClass(h, NativeMethods.BELOW_NORMAL_PRIORITY_CLASS))
                    {
                        tracked.AppliedPriority = true;
                        touched = true;
                    }
                }

                if (ecoQoS)
                {
                    var ppts = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
                    {
                        Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                        ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                        StateMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                    };
                    if (NativeMethods.SetProcessInformation(h, NativeMethods.ProcessPowerThrottling, ref ppts, PowerThrottlingSize))
                    {
                        tracked.AppliedEcoQoS = true;
                        touched = true;
                    }
                }
                else if (tracked.AppliedEcoQoS)
                {
                    ResetEcoQoS(h);
                    tracked.AppliedEcoQoS = false;
                }

                if (trimRam)
                {
                    NativeMethods.EmptyWorkingSet(h);
                }

                if (touched)
                {
                    updated = tracked;
                }

                return touched;
            }
            finally
            {
                NativeMethods.CloseHandle(h);
            }
        }

        public static void RestoreSingleProcess(ModifiedPidState rec)
        {
            IntPtr h = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_INFORMATION,
                false,
                rec.Pid);
            if (h == IntPtr.Zero) return;

            try
            {
                long c, e, k, u;
                if (!NativeMethods.GetProcessTimes(h, out c, out e, out k, out u) ||
                    c != rec.CreationTimeFileTime)
                {
                    return; // PID was recycled by OS — do not touch!
                }

                if (!string.IsNullOrEmpty(rec.ExePath))
                {
                    string actualExe = ProcessProtector.TryQueryExePath(h);
                    if (!string.IsNullOrEmpty(actualExe) &&
                        !actualExe.Equals(rec.ExePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                if (rec.AppliedAffinity && rec.OriginalAffinity != 0)
                {
                    NativeMethods.SetProcessAffinityMask(h, (UIntPtr)rec.OriginalAffinity);
                }

                if (rec.AppliedCpuSets)
                {
                    NativeMethods.SetProcessDefaultCpuSets(h, null, 0);
                }

                if (rec.AppliedPriority && rec.OriginalPriority != 0)
                {
                    NativeMethods.SetPriorityClass(h, rec.OriginalPriority);
                }

                if (rec.AppliedEcoQoS)
                {
                    ResetEcoQoS(h);
                }
            }
            finally
            {
                NativeMethods.CloseHandle(h);
            }
        }

        private static void ResetEcoQoS(IntPtr hProcess)
        {
            var reset = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = 0,
                StateMask = 0
            };
            NativeMethods.SetProcessInformation(hProcess, NativeMethods.ProcessPowerThrottling, ref reset, PowerThrottlingSize);
        }
    }
}
