// /*
//  * @file HostGraphicsCapabilityReport.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Hardware\HostGraphicsCapabilityReport.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Globalization;
using IraRationis.Graphics.Device.Hardware.Models;

namespace IraRationis.Graphics.Device.Hardware;

public static class HostGraphicsCapabilityReport
{
    public static void WriteTo(
        TextWriter writer,
        HostGraphicsCapabilitySnapshot capabilities)
    {
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentNullException.ThrowIfNull(argument: capabilities);

        writer.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[hardware] gpuAdapter={capabilities.AdapterName}; vendor=0x{capabilities.VendorId:X4}; device=0x{capabilities.DeviceId:X4}; dedicatedVideoMiB={FormatMebibytes(bytes: capabilities.DedicatedVideoMemoryBytes)}; dedicatedSystemMiB={FormatMebibytes(bytes: capabilities.DedicatedSystemMemoryBytes)}; sharedSystemMiB={FormatMebibytes(bytes: capabilities.SharedSystemMemoryBytes)};"));

        writer.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[hardware] raytracingTierProbe={capabilities.RaytracingTierProbeResult}; shaderModel65Probe=0x{capabilities.ShaderModel65ProbeResult:X}; shaderModelQueryCeiling=6.5;"));

        WriteMemoryBudget(
            writer: writer,
            capabilities: capabilities);
    }

    private static void WriteMemoryBudget(
        TextWriter writer,
        HostGraphicsCapabilitySnapshot capabilities)
    {
        var memoryBudget = capabilities.LocalMemoryBudget;

        if (memoryBudget is null)
        {
            writer.WriteLine(
                value: FormattableString.Invariant(
                    formattable:
                    $"[hardware] gpuLocalBudget=unavailable; queryHResult=0x{unchecked((uint)capabilities.LocalMemoryQueryResult):X8}; node=0; capturedAtUtc={capabilities.CapturedAtUtc:O};"));

            return;
        }

        writer.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[hardware] gpuLocalBudgetMiB={FormatMebibytes(bytes: memoryBudget.BudgetBytes)}; gpuLocalUsageMiB={FormatMebibytes(bytes: memoryBudget.CurrentUsageBytes)}; gpuLocalHeadroomMiB={FormatMebibytes(bytes: memoryBudget.HeadroomBytes)}; node=0; budgetSnapshot=True; capturedAtUtc={capabilities.CapturedAtUtc:O};"));
    }

    private static string FormatMebibytes(
        ulong bytes)
    {
        return (bytes / 1048576.0).ToString(
            format: "F1",
            provider: CultureInfo.InvariantCulture);
    }
}
