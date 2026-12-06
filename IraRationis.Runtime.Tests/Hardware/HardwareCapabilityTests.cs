// /*
//  * @file HardwareCapabilityTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Hardware\HardwareCapabilityTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Globalization;
using System.Runtime.InteropServices;
using IraRationis.Core.Hardware;
using IraRationis.Core.Hardware.Models;

namespace IraRationis.Runtime.Tests.Hardware;

internal static class HardwareCapabilityTests
{
    public static void Run()
    {
        ReportSeparatesPhysicalMemoryAndGarbageCollectorBudget();

        ReportPreservesUnavailablePhysicalMemory();
    }

    private static void ReportSeparatesPhysicalMemoryAndGarbageCollectorBudget()
    {
        var capabilities = new HardwareCapabilitySnapshot(
            processArchitecture: Architecture.X64,
            effectiveProcessorCount: 6,
            usableInstructionSets: CpuInstructionSets.Sse2 | CpuInstructionSets.Avx2,
            totalPhysicalMemoryBytes: 64UL << 20,
            availablePhysicalMemoryBytes: 8UL << 20,
            garbageCollectorMemoryBudgetBytes: 256L << 20);

        using var output = new StringWriter(formatProvider: CultureInfo.GetCultureInfo(name: "fr-FR"));

        HardwareCapabilityReport.WriteTo(
            writer: output,
            capabilities: capabilities);

        var report = output.ToString();

        Require(
            condition: report.Contains(
                value: "effectiveProcessors=6;",
                comparisonType: StringComparison.Ordinal),
            message: "Process CPU count");

        Require(
            condition: report.Contains(
                value: "usableSimd=Sse2, Avx2;",
                comparisonType: StringComparison.Ordinal),
            message: "Usable instruction sets");

        Require(
            condition: report.Contains(
                value: "physicalTotalMiB=64.0;",
                comparisonType: StringComparison.Ordinal),
            message: "Physical memory total");

        Require(
            condition: report.Contains(
                value: "physicalAvailableMiB=8.0;",
                comparisonType: StringComparison.Ordinal),
            message: "Physical memory availability");

        Require(
            condition: report.Contains(
                value: "gcMemoryBudgetMiB=256.0;",
                comparisonType: StringComparison.Ordinal),
            message: "Separate invariant GC budget");
    }

    private static void ReportPreservesUnavailablePhysicalMemory()
    {
        var capabilities = new HardwareCapabilitySnapshot(
            processArchitecture: Architecture.Arm64,
            effectiveProcessorCount: 1,
            usableInstructionSets: CpuInstructionSets.None,
            totalPhysicalMemoryBytes: null,
            availablePhysicalMemoryBytes: null,
            garbageCollectorMemoryBudgetBytes: 1024L << 20);

        using var output = new StringWriter(formatProvider: CultureInfo.InvariantCulture);

        HardwareCapabilityReport.WriteTo(
            writer: output,
            capabilities: capabilities);

        var report = output.ToString();

        Require(
            condition: report.Contains(
                value: "usableSimd=Scalar;",
                comparisonType: StringComparison.Ordinal),
            message: "Scalar fallback");

        Require(
            condition: report.Contains(
                value: "physicalTotalMiB=unavailable;",
                comparisonType: StringComparison.Ordinal),
            message: "Unknown physical total");

        Require(
            condition: report.Contains(
                value: "physicalAvailableMiB=unavailable;",
                comparisonType: StringComparison.Ordinal),
            message: "GC budget must not substitute for unknown physical availability");

        Require(
            condition: report.Contains(
                value: "gcMemoryBudgetMiB=1024.0;",
                comparisonType: StringComparison.Ordinal),
            message: "GC budget remains available");
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
