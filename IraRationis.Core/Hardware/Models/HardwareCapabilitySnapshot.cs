// /*
//  * @file HardwareCapabilitySnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\Models\HardwareCapabilitySnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Core.Hardware.Models;

public sealed record HardwareCapabilitySnapshot
{
    public HardwareCapabilitySnapshot(
        Architecture processArchitecture,
        int effectiveProcessorCount,
        CpuInstructionSets usableInstructionSets,
        ulong? totalPhysicalMemoryBytes,
        ulong? availablePhysicalMemoryBytes,
        long garbageCollectorMemoryBudgetBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: effectiveProcessorCount,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfNegative(value: garbageCollectorMemoryBudgetBytes);

        ProcessArchitecture = processArchitecture;
        EffectiveProcessorCount = effectiveProcessorCount;
        UsableInstructionSets = usableInstructionSets;
        TotalPhysicalMemoryBytes = totalPhysicalMemoryBytes;
        AvailablePhysicalMemoryBytes = availablePhysicalMemoryBytes;
        GarbageCollectorMemoryBudgetBytes = garbageCollectorMemoryBudgetBytes;
    }

    public Architecture ProcessArchitecture
    {
        get;
    }

    public int EffectiveProcessorCount
    {
        get;
    }

    public CpuInstructionSets UsableInstructionSets
    {
        get;
    }

    public ulong? TotalPhysicalMemoryBytes
    {
        get;
    }

    public ulong? AvailablePhysicalMemoryBytes
    {
        get;
    }

    public long GarbageCollectorMemoryBudgetBytes
    {
        get;
    }
}
