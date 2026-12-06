// /*
//  * @file HardwareCapabilityReport.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\HardwareCapabilityReport.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Globalization;
using IraRationis.Core.Hardware.Models;

namespace IraRationis.Core.Hardware;

public static class HardwareCapabilityReport
{
    public static void WriteTo(
        TextWriter writer,
        HardwareCapabilitySnapshot capabilities)
    {
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentNullException.ThrowIfNull(argument: capabilities);

        var instructionSets = capabilities.UsableInstructionSets == CpuInstructionSets.None
            ? "Scalar"
            : capabilities.UsableInstructionSets.ToString();

        writer.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[hardware] processArchitecture={capabilities.ProcessArchitecture}; effectiveProcessors={capabilities.EffectiveProcessorCount}; usableSimd={instructionSets}; scalarFallback=True;"));

        writer.WriteLine(
            value:
            $"[hardware] physicalTotalMiB={FormatPhysicalMemory(bytes: capabilities.TotalPhysicalMemoryBytes)}; physicalAvailableMiB={FormatPhysicalMemory(bytes: capabilities.AvailablePhysicalMemoryBytes)}; gcMemoryBudgetMiB={FormatMebibytes(bytes: (ulong)capabilities.GarbageCollectorMemoryBudgetBytes)}; memorySnapshot=True;");
    }

    private static string FormatPhysicalMemory(
        ulong? bytes)
    {
        return bytes.HasValue
            ? FormatMebibytes(bytes: bytes.Value)
            : "unavailable";
    }

    private static string FormatMebibytes(
        ulong bytes)
    {
        return (bytes / 1048576.0).ToString(
            format: "F1",
            provider: CultureInfo.InvariantCulture);
    }
}
