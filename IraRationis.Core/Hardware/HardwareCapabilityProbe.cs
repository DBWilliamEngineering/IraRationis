// /*
//  * @file HardwareCapabilityProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\HardwareCapabilityProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using IraRationis.Core.Hardware.Models;

namespace IraRationis.Core.Hardware;

public static class HardwareCapabilityProbe
{
    public static HardwareCapabilitySnapshot Capture()
    {
        var hasPhysicalMemory = PhysicalMemoryProbe.TryCapture(memoryStatus: out var memoryStatus);
        var garbageCollectorMemory = GC.GetGCMemoryInfo();

        return new HardwareCapabilitySnapshot(
            processArchitecture: RuntimeInformation.ProcessArchitecture,
            effectiveProcessorCount: Environment.ProcessorCount,
            usableInstructionSets: CaptureUsableInstructionSets(),
            totalPhysicalMemoryBytes: hasPhysicalMemory
                ? memoryStatus.TotalPhysicalBytes
                : null,
            availablePhysicalMemoryBytes: hasPhysicalMemory
                ? memoryStatus.AvailablePhysicalBytes
                : null,
            garbageCollectorMemoryBudgetBytes: garbageCollectorMemory.TotalAvailableMemoryBytes);
    }

    private static CpuInstructionSets CaptureUsableInstructionSets()
    {
        // Runtime checks include OS/runtime availability; CPUID alone does not.
        return Include(
                supported: Sse2.IsSupported,
                instructionSet: CpuInstructionSets.Sse2)
            | Include(
                supported: Sse3.IsSupported,
                instructionSet: CpuInstructionSets.Sse3)
            | Include(
                supported: Ssse3.IsSupported,
                instructionSet: CpuInstructionSets.Ssse3)
            | Include(
                supported: Sse41.IsSupported,
                instructionSet: CpuInstructionSets.Sse41)
            | Include(
                supported: Sse42.IsSupported,
                instructionSet: CpuInstructionSets.Sse42)
            | Include(
                supported: Avx.IsSupported,
                instructionSet: CpuInstructionSets.Avx)
            | Include(
                supported: Avx2.IsSupported,
                instructionSet: CpuInstructionSets.Avx2)
            | Include(
                supported: Fma.IsSupported,
                instructionSet: CpuInstructionSets.Fma)
            | Include(
                supported: Avx512F.IsSupported,
                instructionSet: CpuInstructionSets.Avx512F)
            | Include(
                supported: Avx512BW.IsSupported,
                instructionSet: CpuInstructionSets.Avx512Bw)
            | Include(
                supported: Avx512DQ.IsSupported,
                instructionSet: CpuInstructionSets.Avx512Dq)
            | Include(
                supported: Avx512F.VL.IsSupported,
                instructionSet: CpuInstructionSets.Avx512Vl)
            | Include(
                supported: AdvSimd.IsSupported,
                instructionSet: CpuInstructionSets.AdvSimd);
    }

    private static CpuInstructionSets Include(
        bool supported,
        CpuInstructionSets instructionSet)
    {
        return supported
            ? instructionSet
            : CpuInstructionSets.None;
    }
}
