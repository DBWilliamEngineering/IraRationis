// /*
//  * @file GraphicsCapabilityTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Hardware\GraphicsCapabilityTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Globalization;
using IraRationis.Graphics.Device.Hardware;
using IraRationis.Graphics.Device.Hardware.Models;

namespace IraRationis.Runtime.Tests.Hardware;

internal static class GraphicsCapabilityTests
{
    public static void Run()
    {
        MemoryHeadroomSaturatesAtZero();

        ReportKeepsUnknownBudgetUnavailable();
    }

    private static void MemoryHeadroomSaturatesAtZero()
    {
        Require(
            condition: new GraphicsMemoryBudgetSnapshot(
                budgetBytes: 100,
                currentUsageBytes: 40).HeadroomBytes
            == 60,
            message: "Headroom below budget");

        Require(
            condition: new GraphicsMemoryBudgetSnapshot(
                budgetBytes: 100,
                currentUsageBytes: 100).HeadroomBytes
            == 0,
            message: "No headroom at budget");

        Require(
            condition: new GraphicsMemoryBudgetSnapshot(
                budgetBytes: 100,
                currentUsageBytes: 101).HeadroomBytes
            == 0,
            message: "Over-budget usage does not wrap");

        Require(
            condition: new GraphicsMemoryBudgetSnapshot(
                budgetBytes: ulong.MaxValue,
                currentUsageBytes: 0).HeadroomBytes
            == ulong.MaxValue,
            message: "Full-width memory counters");
    }

    private static void ReportKeepsUnknownBudgetUnavailable()
    {
        var capabilities = new HostGraphicsCapabilitySnapshot
        {
            AdapterName = "Synthetic adapter",
            VendorId = 0x1234,
            DeviceId = 0x5678,
            DedicatedVideoMemoryBytes = 24UL << 30,
            DedicatedSystemMemoryBytes = 0,
            SharedSystemMemoryBytes = 16UL << 30,
            LocalMemoryBudget = null,
            LocalMemoryQueryResult = unchecked((int)0x80004002),
            RaytracingTierProbeResult = 0,
            ShaderModel65ProbeResult = 0x65,
            CapturedAtUtc = DateTimeOffset.UnixEpoch
        };

        using var output = new StringWriter(formatProvider: CultureInfo.GetCultureInfo(name: "fr-FR"));

        HostGraphicsCapabilityReport.WriteTo(
            writer: output,
            capabilities: capabilities);

        var report = output.ToString();

        Require(
            condition: report.Contains(
                value: "dedicatedVideoMiB=24576.0;",
                comparisonType: StringComparison.Ordinal),
            message: "Physical capacity reported");

        Require(
            condition: report.Contains(
                value: "gpuLocalBudget=unavailable;",
                comparisonType: StringComparison.Ordinal),
            message: "Failed query stays unavailable");

        Require(
            condition: report.Contains(
                value: "queryHResult=0x80004002;",
                comparisonType: StringComparison.Ordinal),
            message: "Query failure preserved");

        Require(
            condition: !report.Contains(
                value: "gpuLocalHeadroomMiB=",
                comparisonType: StringComparison.Ordinal),
            message: "Capacity cannot replace headroom");

        Require(
            condition: report.Contains(
                value: "shaderModelQueryCeiling=6.5;",
                comparisonType: StringComparison.Ordinal),
            message: "Bounded shader model probe");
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
