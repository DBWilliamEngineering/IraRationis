/*
 * @file DecorationBlendEvidence.cs
 * @description Captures the sparse color outputs and bounded input bindings of the decoration blend pass.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string DecorationVertexHash = "09653D01707F785D014B58B292F487D7C5ACF4F1D1208BAA1AE3FD516E9D9FCB";
    private const string DecorationPixelHash = "EABE3F77918002BDB698FD1529F3D3D30C16334491A7C59656DD3FD521EFA1B4";
    private const uint DecorationMaterialTableSlot = 1;
    private const ulong DecorationConstantsTableOffset = 32;
    private const int DecorationConstantsBytes = 144;
    private const int MaximumDecorationMaterialBytes = 16 * 1024;
    private const int FirstTextureIndexOffset = 0x20;
    private const int SecondTextureIndexOffset = 0x40;
    private const int MaterialBeginOffset = 0x78;
    private const int MaterialEndOffset = 0x7C;
    private const int DecorationFlagsOffset = 0x80;

    private static void WriteDecorationBlendEvidence(TextWriter report, RecordedCommandState state,
        GraphicsPipelineMetadata pipeline, string? directory)
    {
        if (!pipeline.CompleteStream || pipeline.Root != state.Graphics.Signature || pipeline.Shaders.Count != 2 ||
            !pipeline.Shaders.Any(static shader => shader.Stage == 1 && shader.Hash == DecorationVertexHash) ||
            pipeline.Shaders.FirstOrDefault(static shader => shader.Stage == 2 && shader.Hash == DecorationPixelHash)
                is not { } pixel ||
            pipeline.State.FirstOrDefault(static record => record.Kind == 8) is not { } blend ||
            pipeline.State.FirstOrDefault(static record => record.Kind == 15) is not { } formats ||
            ShaderContainer.Parse(pixel.Container.Bytes).Part("OSG1") is not { } output ||
            !SparseColorOutputLayout.TryRead(output.Data.Span, blend.Bytes, formats.Bytes, out var layout) ||
            state.Targets.Length != layout.BoundSlots)
        {
            return;
        }

        report.WriteLine($"[graphics] Decoration blend outputs: boundSlots={layout.BoundSlots}, " +
                         $"shaderMask=0x{layout.ShaderOutputs:X2}, writableMask=0x{layout.WritableOutputs:X2}.");

        Span<byte> constants = stackalloc byte[DecorationConstantsBytes];

        if (!state.Graphics.Tables.TryGetValue(DecorationMaterialTableSlot, out var table) ||
            table == 0 || table > ulong.MaxValue - DecorationConstantsTableOffset - (uint)sizeof(ConstantDescriptor) ||
            !TryReadMappingRecord(table + DecorationConstantsTableOffset, out ConstantDescriptor constant) ||
            constant.Tag != ConstantTag || constant.Size != DecorationConstantsBytes ||
            !TryReadGuestMemory(constant.Address, constants))
        {
            report.WriteLine("[graphics] Decoration blend constant snapshot unavailable.");

            return;
        }

        var firstTexture = BinaryPrimitives.ReadUInt32LittleEndian(constants[FirstTextureIndexOffset..]);
        var secondTexture = BinaryPrimitives.ReadUInt32LittleEndian(constants[SecondTextureIndexOffset..]);
        var materialBegin = BinaryPrimitives.ReadUInt32LittleEndian(constants[MaterialBeginOffset..]);
        var materialEnd = BinaryPrimitives.ReadUInt32LittleEndian(constants[MaterialEndOffset..]);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(constants[DecorationFlagsOffset..]);

        report.WriteLine($"[graphics] Decoration blend inputs at recording: firstIndex={firstTexture}, " +
                         $"secondIndex={secondTexture}, materials={materialBegin}..{materialEnd}, flags=0x{flags:X}.");

        WriteDecorationTextureCandidate(report, state, firstTexture);

        if (secondTexture != firstTexture)
        {
            WriteDecorationTextureCandidate(report, state, secondTexture);
        }

        if (directory is null)
        {
            return;
        }

        File.WriteAllBytes(Path.Combine(directory, "decoration-constants.bin"), constants.ToArray());

        if (!TryDescribeMeshPlacedBuffer(table, raw: false, out var materials) ||
            materials.Length > MaximumDecorationMaterialBytes)
        {
            report.WriteLine("[graphics] Decoration blend material snapshot is outside the supported capture range.");

            return;
        }

        var materialBytes = new byte[materials.Length];

        if (TryReadGuestMemory(materials.Address, materialBytes))
        {
            File.WriteAllBytes(Path.Combine(directory, "decoration-materials.bin"), materialBytes);
        }
    }

    private static void WriteDecorationTextureCandidate(TextWriter report, RecordedCommandState state, uint index)
    {
        const uint shaderResourceHeapKind = 0;

        foreach (var value in state.Heaps)
        {
            if (!IsDescriptorHeap(value))
            {
                continue;
            }

            var heap = (DescriptorHeapObject*)value;
            var offset = (ulong)index * DescriptorStride(shaderResourceHeapKind);

            if (heap->Description.Kind != shaderResourceHeapKind || index >= heap->Description.Count ||
                heap->Start == 0 || offset > ulong.MaxValue - heap->Start)
            {
                continue;
            }

            var address = heap->Start + offset;

            if (!TryReadMappingRecord(address, out DescriptorToken token) || token.Tag != DescriptorTag)
            {
                report.WriteLine($"[graphics] Decoration blend texture candidate: index={index}, heap=0x{heap->Start:X}, unresolved token.");

                continue;
            }

            DescriptorMetadata? descriptor;

            lock (DescriptorGate)
            {
                _ = DescriptorRecords.TryGetValue(token.Id, out descriptor);
            }

            if (descriptor == null || descriptor.Kind != token.Kind)
            {
                continue;
            }

            var bytes = descriptor.Description is { Length: <= 64 } view ? Convert.ToHexString(view) : "none";
            var backing = descriptor.Extra is { Length: <= 56 } extra ? Convert.ToHexString(extra) : "none";

            report.WriteLine($"[graphics] Decoration blend texture candidate: index={index}, heap=0x{heap->Start:X}, " +
                             $"kind={token.Kind}, token={token.Id}, generation={descriptor.ResourceGeneration}, " +
                             $"view={bytes}, placedResource={backing}.");
        }
    }
}
