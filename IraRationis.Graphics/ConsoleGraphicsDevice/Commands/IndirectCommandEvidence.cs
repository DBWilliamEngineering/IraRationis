// /*
//  * @file IndirectCommandEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\IndirectCommandEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file IndirectCommandEvidence.cs
 * @description Captures the retained layout, buffers and bound pipeline when indirect execution is refused.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Globalization;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int SignatureArgumentDwords = 4;

    private const int MaximumIndirectEvidenceArguments = 16;

    private static void CaptureIndirectCommand(
        nint list,
        nint signature,
        uint max,
        nint arguments,
        ulong offset,
        nint count,
        ulong countOffset)
    {
        var captureState = StateFor(self: list);

        if (!TryClaimGraphicsEvidence(
                state: captureState,
                family: "indirect",
                root: captureState.Compute.Signature,
                alternateRoot: captureState.Graphics.Signature,
                signature: signature))
        {
            return;
        }

        using var report = new StringWriter(formatProvider: CultureInfo.InvariantCulture);
        var captureCompute = false;

        try
        {
            var state = StateFor(self: list);
            ComputePipelineState? compute;
            GraphicsPipelineMetadata? graphics;

            lock (PipelineGate)
            {
                _ = ComputePipelines.TryGetValue(
                    key: state.Pipeline,
                    value: out compute);

                _ = GraphicsPipelines.TryGetValue(
                    key: state.Pipeline,
                    value: out graphics);
            }

            captureCompute = compute is not null;

            report.WriteLine(
                value: $"[graphics] IRX-INDIRECT: max={max}; listType={*(uint*)(list + 0x10)}; "
                + $"priorBoundaries={state.MemoryBoundaries.Count}; pipeline=0x{state.Pipeline:X}.");

            DescribeIndirectSignature(
                report: report,
                signature: signature);

            DescribeIndirectBuffer(
                report: report,
                label: "arguments",
                value: arguments,
                offset: offset);

            DescribeIndirectBuffer(
                report: report,
                label: "count",
                value: count,
                offset: countOffset);

            for (var index = state.MemoryBoundaries.Count - 1; index >= 0; index--)
            {
                if (state.MemoryBoundaries[index: index].Copy?.HeapCompaction is not { } compaction)
                {
                    continue;
                }

                report.WriteLine(
                    value: $"[graphics] IRX-INDIRECT prior heap compaction: boundary={index}; "
                    + $"status=0x{compaction.Status.Resource:X}; "
                    + $"sameArgumentObject={compaction.Status.Resource == arguments}; "
                    + $"sameCountObject={compaction.Status.Resource == count}.");

                break;
            }

            if (compute is not null)
            {
                report.WriteLine(
                    value: $"[graphics] IRX-INDIRECT compute shader={compute.Hash}; "
                    + $"rootMatches={compute.Root == state.Compute.Signature}.");
            }

            if (graphics is not null)
            {
                foreach (var shader in graphics.Shaders)
                {
                    report.WriteLine(value: $"[graphics] IRX-INDIRECT graphics shader={shader.Hash}.");
                }
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            report.WriteLine(value: $"[graphics] IRX-INDIRECT evidence incomplete: {exception.Message}");
        }

        Console.Error.Write(value: report.ToString());

        if (captureCompute)
        {
            CaptureCompute(
                self: list,
                coordinateX: null,
                coordinateY: null,
                coordinateZ: null);
        }
    }

    private static void DescribeIndirectSignature(
        TextWriter report,
        nint signature)
    {
        if (!IsCommandSignature(value: signature))
        {
            report.WriteLine(value: $"[graphics] IRX-INDIRECT signature: invalid object 0x{signature:X}.");

            return;
        }

        var layout = (CommandSignatureObject*)signature;

        report.WriteLine(
            value: $"[graphics] IRX-INDIRECT signature: stride={layout->Stride}; "
            + $"arguments={layout->Count}; nodes=0x{layout->Nodes:X}; root=0x{layout->Root:X}.");

        var words = (uint*)(layout + 1);

        var descriptorCount = Math.Min(
            val1: layout->Count,
            val2: MaximumIndirectEvidenceArguments);

        for (var index = 0; index < descriptorCount; index++, words += SignatureArgumentDwords)
        {
            report.WriteLine(
                value: $"[graphics] IRX-INDIRECT signature[{index}]: "
                + $"kind={words[0]}; payload={words[1]:X8},{words[2]:X8},{words[3]:X8}.");
        }
    }

    private static void DescribeIndirectBuffer(
        TextWriter report,
        string label,
        nint value,
        ulong offset)
    {
        if (!IsResource(value: value))
        {
            report.WriteLine(value: $"[graphics] IRX-INDIRECT {label}: object=0x{value:X}; offset={offset}.");

            return;
        }

        var resource = (ResourceObject*)value;

        var isBuffer = resource->Description.Dimension
            == (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER;

        report.WriteLine(
            value: $"[graphics] IRX-INDIRECT {label}: object=0x{value:X}; generation={resource->Generation}; "
            + $"offset={offset}; buffer={isBuffer}; width={resource->Description.Width}; "
            + $"backing=0x{resource->Address:X}; host=0x{resource->HostResource:X}; "
            + $"writer=0x{resource->HostWriterQueue:X}.");
    }
}
