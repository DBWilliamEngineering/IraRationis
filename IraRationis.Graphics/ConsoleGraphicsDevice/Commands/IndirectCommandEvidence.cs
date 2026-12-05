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
    private static void CaptureIndirectCommand(nint list, nint signature, uint max, nint arguments, ulong offset,
        nint count, ulong countOffset)
    {
        var captureState = StateFor(list);

        if (!TryClaimGraphicsEvidence(captureState, "indirect", captureState.Compute.Signature,
                captureState.Graphics.Signature, signature))
        {
            return;
        }

        using var report = new StringWriter(CultureInfo.InvariantCulture);
        var captureCompute = false;

        try
        {
            var state = StateFor(list);
            ComputePipelineState? compute;
            GraphicsPipelineMetadata? graphics;

            lock (PipelineGate)
            {
                _ = ComputePipelines.TryGetValue(state.Pipeline, out compute);
                _ = GraphicsPipelines.TryGetValue(state.Pipeline, out graphics);
            }

            captureCompute = compute is not null;
            report.WriteLine(
                $"[graphics] IRX-INDIRECT: max={max}; listType={*(uint*)(list + 0x10)}; " +
                $"priorBoundaries={state.MemoryBoundaries.Count}; pipeline=0x{state.Pipeline:X}.");

            DescribeIndirectSignature(report, signature);
            DescribeIndirectBuffer(report, "arguments", arguments, offset);
            DescribeIndirectBuffer(report, "count", count, countOffset);

            for (var index = state.MemoryBoundaries.Count - 1; index >= 0; index--)
            {
                if (state.MemoryBoundaries[index].Copy?.HeapCompaction is not { } compaction)
                {
                    continue;
                }

                report.WriteLine($"[graphics] IRX-INDIRECT prior heap compaction: boundary={index}; " +
                                 $"status=0x{compaction.Status.Resource:X}; " +
                                 $"sameArgumentObject={compaction.Status.Resource == arguments}; " +
                                 $"sameCountObject={compaction.Status.Resource == count}.");

                break;
            }

            if (compute is not null)
            {
                report.WriteLine($"[graphics] IRX-INDIRECT compute shader={compute.Hash}; " +
                                 $"rootMatches={compute.Root == state.Compute.Signature}.");
            }

            if (graphics is not null)
            {
                foreach (var shader in graphics.Shaders)
                {
                    report.WriteLine($"[graphics] IRX-INDIRECT graphics shader={shader.Hash}.");
                }
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            report.WriteLine($"[graphics] IRX-INDIRECT evidence incomplete: {exception.Message}");
        }

        Console.Error.Write(report.ToString());

        if (captureCompute)
        {
            CaptureCompute(list, null, null, null);
        }
    }

    private static void DescribeIndirectSignature(TextWriter report, nint signature)
    {
        if (!IsCommandSignature(signature))
        {
            report.WriteLine($"[graphics] IRX-INDIRECT signature: invalid object 0x{signature:X}.");

            return;
        }

        var layout = (CommandSignatureObject*)signature;
        report.WriteLine($"[graphics] IRX-INDIRECT signature: stride={layout->Stride}; " +
                         $"arguments={layout->Count}; nodes=0x{layout->Nodes:X}; root=0x{layout->Root:X}.");

        var words = (uint*)(layout + 1);
        var descriptorCount = Math.Min(layout->Count, MaximumIndirectEvidenceArguments);

        for (var index = 0; index < descriptorCount; index++, words += SignatureArgumentDwords)
        {
            report.WriteLine($"[graphics] IRX-INDIRECT signature[{index}]: " +
                             $"kind={words[0]}; payload={words[1]:X8},{words[2]:X8},{words[3]:X8}.");
        }
    }

    private static void DescribeIndirectBuffer(TextWriter report, string label, nint value, ulong offset)
    {
        if (!IsResource(value))
        {
            report.WriteLine($"[graphics] IRX-INDIRECT {label}: object=0x{value:X}; offset={offset}.");

            return;
        }

        var resource = (ResourceObject*)value;
        var isBuffer = resource->Description.Dimension
                       == (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER;
        report.WriteLine($"[graphics] IRX-INDIRECT {label}: object=0x{value:X}; generation={resource->Generation}; " +
                         $"offset={offset}; buffer={isBuffer}; width={resource->Description.Width}; " +
                         $"backing=0x{resource->Address:X}; host=0x{resource->HostResource:X}; " +
                         $"writer=0x{resource->HostWriterQueue:X}.");
    }
}
