using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FocusTray.Contracts;

namespace FocusTray.Core
{
    public sealed class CpuTopologyResult
    {
        public CpuTopologyInfo Info { get; }
        public uint[] ECoreCpuSetIds { get; }

        public CpuTopologyResult(CpuTopologyInfo info, uint[] eCoreCpuSetIds)
        {
            Info = info;
            ECoreCpuSetIds = eCoreCpuSetIds;
        }
    }

    public static class CpuTopologyDetector
    {
        private struct CoreEntry
        {
            public byte EfficiencyClass;
            public ulong Mask;
            public ushort Group;
        }

        public static CpuTopologyResult Detect()
        {
            var cores = ReadPhysicalCores();
            var eCoreCpuSetIds = new List<uint>();

            if (cores.Count == 0)
            {
                int lpCount = Math.Max(1, Environment.ProcessorCount);
                ulong fallbackMask = lpCount >= 64 ? ulong.MaxValue : ((1UL << lpCount) - 1UL);
                return new CpuTopologyResult(
                    new CpuTopologyInfo(false, lpCount, lpCount, lpCount, 0, fallbackMask, fallbackMask, fallbackMask),
                    Array.Empty<uint>());
            }

            byte minEff = byte.MaxValue;
            byte maxEff = byte.MinValue;
            int logicalCount = 0;
            ulong allMask = 0;

            foreach (var c in cores)
            {
                if (c.Group != 0) continue; // Processor affinity masks apply to Group 0 (<64 LPs)
                if (c.EfficiencyClass < minEff) minEff = c.EfficiencyClass;
                if (c.EfficiencyClass > maxEff) maxEff = c.EfficiencyClass;
                allMask |= c.Mask;
                logicalCount += CountBits(c.Mask);
            }

            if (allMask == 0)
            {
                int lpCount = Math.Max(1, Environment.ProcessorCount);
                allMask = lpCount >= 64 ? ulong.MaxValue : ((1UL << lpCount) - 1UL);
                logicalCount = lpCount;
            }

            bool isHybrid = maxEff > minEff;
            int pCoreCount = 0;
            int eCoreCount = 0;
            ulong pCoreMask = 0;
            ulong eCoreMask = 0;

            if (isHybrid)
            {
                foreach (var c in cores)
                {
                    if (c.Group != 0) continue;
                    if (c.EfficiencyClass == maxEff)
                    {
                        pCoreCount++;
                        pCoreMask |= c.Mask;
                    }
                    else
                    {
                        eCoreCount++;
                        eCoreMask |= c.Mask;
                    }
                }

                ReadECoreCpuSets(maxEff, eCoreCpuSetIds);
            }
            else
            {
                pCoreCount = cores.Count;
                pCoreMask = allMask;
                eCoreMask = allMask;
            }

            var info = new CpuTopologyInfo(
                isHybrid,
                cores.Count,
                logicalCount,
                pCoreCount,
                eCoreCount,
                allMask,
                pCoreMask,
                eCoreMask);

            return new CpuTopologyResult(info, eCoreCpuSetIds.ToArray());
        }

        private static List<CoreEntry> ReadPhysicalCores()
        {
            var result = new List<CoreEntry>();
            uint len = 0;
            NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0) return result;

            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!NativeMethods.GetLogicalProcessorInformationEx(NativeMethods.RelationProcessorCore, buf, ref len))
                    return result;

                int offset = 0;
                while (offset + 32 <= (int)len)
                {
                    int relationship = Marshal.ReadInt32(buf, offset);
                    int size = Marshal.ReadInt32(buf, offset + 4);
                    if (size <= 0 || offset + size > (int)len) break;

                    if (relationship == NativeMethods.RelationProcessorCore)
                    {
                        // PROCESSOR_RELATIONSHIP layout:
                        // +8: BYTE Flags, +9: BYTE EfficiencyClass, +10..29: BYTE Reserved[20],
                        // +30: WORD GroupCount, +32: GROUP_AFFINITY[GroupCount] (Mask:8, Group:2, Reserved[3]:6)
                        byte effClass = Marshal.ReadByte(buf, offset + 9);
                        ushort groupCount = (ushort)Marshal.ReadInt16(buf, offset + 30);
                        for (int g = 0; g < groupCount; g++)
                        {
                            int gaOff = offset + 32 + (g * 16);
                            if (gaOff + 16 > offset + size) break;
                            ulong mask = (ulong)Marshal.ReadInt64(buf, gaOff);
                            ushort group = (ushort)Marshal.ReadInt16(buf, gaOff + 8);
                            result.Add(new CoreEntry { EfficiencyClass = effClass, Mask = mask, Group = group });
                        }
                    }

                    offset += size;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            return result;
        }

        private static void ReadECoreCpuSets(byte maxEfficiencyClass, List<uint> eCoreCpuSetIds)
        {
            uint len = 0;
            NativeMethods.GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
            if (len == 0) return;

            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!NativeMethods.GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0))
                    return;

                int offset = 0;
                while (offset + 24 <= (int)len)
                {
                    uint size = (uint)Marshal.ReadInt32(buf, offset);
                    uint type = (uint)Marshal.ReadInt32(buf, offset + 4);
                    if (size == 0 || offset + (int)size > (int)len) break;

                    if (type == 0) // CpuSetInformation
                    {
                        uint id = (uint)Marshal.ReadInt32(buf, offset + 8);
                        ushort group = (ushort)Marshal.ReadInt16(buf, offset + 12);
                        byte effClass = Marshal.ReadByte(buf, offset + 18);
                        if (group == 0 && effClass < maxEfficiencyClass)
                        {
                            eCoreCpuSetIds.Add(id);
                        }
                    }

                    offset += (int)size;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private static int CountBits(ulong mask)
        {
            int count = 0;
            while (mask != 0)
            {
                mask &= mask - 1;
                count++;
            }
            return count;
        }
    }
}
