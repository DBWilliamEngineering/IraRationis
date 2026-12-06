// /*
//  * @file DecorationBlendEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\DecorationBlendEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file DecorationBlendEvidence.cs
 * @description Captures the color outputs and bounded input bindings of decoration material passes.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int DecorationEvidenceTargetCount = 5;

    private const byte DecorationPrimaryOutput = 1;

    private const int MaximumDecorationMaterialBytes = 16 * 1024;

    private const int FirstTextureIndexOffset = 0x20;

    private const int OutputTextureIndexStride = 0x10;

    private const int MaterialBeginOffset = 0x78;

    private const int MaterialEndOffset = 0x7C;

    private const int DecorationFlagsOffset = 0x80;

    private static void WriteDecorationBlendEvidence(
        TextWriter report,
        RecordedCommandState state,
        GraphicsPipelineMetadata pipeline,
        string? directory)
    {
        if (!pipeline.CompleteStream
            || pipeline.Root != state.Graphics.Signature
            || !IsRootSignature(value: pipeline.Root)
            || pipeline.Shaders.Count != 2
            || !pipeline.Shaders.Any(
                predicate: static shader =>
                    shader.Stage == 1 && shader.Hash == DecorationAtlasCompiler.VertexHash)
            || pipeline.Shaders.FirstOrDefault(predicate: static shader => shader.Stage == 2) is not { } pixel
            || Convert.ToHexString(inArray: SHA256.HashData(source: RootSignatureBlob(value: pipeline.Root)))
            != AtlasRootHash
            || pipeline.State.FirstOrDefault(predicate: static record => record.Kind == 8) is not { } blend
            || pipeline.State.FirstOrDefault(predicate: static record => record.Kind == 15) is not { } formats)
        {
            return;
        }

        var container = ShaderContainer.Parse(memory: pixel.Container.Bytes);

        if (container.Part(fourCc: "OSG1") is not { } output
            || !SparseColorOutputLayout.TryRead(
                signature: output.Data.Span,
                blend: blend.Bytes,
                formats: formats.Bytes,
                layout: out var layout)
            || layout.BoundSlots != DecorationEvidenceTargetCount
            || layout.BoundSlots != state.Targets.Length
            || layout.WritableOutputs != layout.ShaderOutputs
            || (layout.ShaderOutputs & DecorationPrimaryOutput) == 0)
        {
            return;
        }

        var passName = pixel.Hash == DecorationBlendCompiler.PixelHash
            ? "Decoration blend"
            : "Decoration material";

        report.WriteLine(
            value: $"[graphics] {passName} outputs: boundSlots={layout.BoundSlots}, "
            + $"shaderMask=0x{layout.ShaderOutputs:X2}, writableMask=0x{layout.WritableOutputs:X2}.");

        Span<byte> constants = stackalloc byte[DecorationAtlasCompiler.ConstantBytes];

        if (!TryGetDecorationEvidenceHandles(
                state: state,
                container: container,
                materialHandle: out var materialHandle,
                constantHandle: out var constantHandle)
            || !TryReadConstantDescriptor(
                address: constantHandle,
                minimum: constants.Length,
                descriptor: out var constant)
            || constant.Size != constants.Length
            || !TryReadDecorationEvidenceBytes(
                address: constant.Address,
                destination: constants)
            || !TryReadConstantDescriptor(
                address: constantHandle,
                minimum: constants.Length,
                descriptor: out var currentConstant)
            || !MatchesConstantDescriptor(
                leftDescriptor: constant,
                rightDescriptor: currentConstant))
        {
            report.WriteLine(value: $"[graphics] {passName} constant snapshot unavailable.");

            return;
        }

        var materialBegin = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[MaterialBeginOffset..]);
        var materialEnd = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[MaterialEndOffset..]);
        var flags = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[DecorationFlagsOffset..]);

        report.WriteLine(
            value:
            $"[graphics] {passName} inputs at recording: materials={materialBegin}..{materialEnd}, flags=0x{flags:X}.");

        for (var slot = 0; slot < layout.BoundSlots; slot++)
        {
            if ((layout.ShaderOutputs & (1U << slot)) == 0)
            {
                continue;
            }

            var offset = FirstTextureIndexOffset + slot * OutputTextureIndexStride;
            var index = BinaryPrimitives.ReadUInt32LittleEndian(source: constants[offset..]);

            report.WriteLine(value: $"[graphics] {passName} base candidate: slot={slot}, index={index}.");

            WriteDecorationTextureCandidate(
                report: report,
                state: state,
                passName: passName,
                index: index);
        }

        if (directory is null)
        {
            return;
        }

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: "decoration-constants.bin"),
            bytes: constants.ToArray());

        if (!TryReadMappingRecord(
                address: materialHandle,
                result: out DescriptorToken materialToken)
            || !TryDescribeMeshPlacedBuffer(
                handle: materialHandle,
                raw: false,
                buffer: out var materials)
            || materials.Length > MaximumDecorationMaterialBytes)
        {
            report.WriteLine(value: $"[graphics] {passName} material snapshot is outside the supported capture range.");

            return;
        }

        var materialBytes = new byte[materials.Length];

        if (TryReadDecorationEvidenceBytes(
                address: materials.Address,
                destination: materialBytes)
            && TryReadMappingRecord(
                address: materialHandle,
                result: out DescriptorToken currentMaterial)
            && currentMaterial.Id == materialToken.Id
            && currentMaterial.Kind == materialToken.Kind
            && currentMaterial.Tag == materialToken.Tag)
        {
            File.WriteAllBytes(
                path: Path.Combine(
                    path1: directory,
                    path2: "decoration-materials.bin"),
                bytes: materialBytes);

            return;
        }

        report.WriteLine(value: $"[graphics] {passName} material snapshot unreadable or changed during recording.");
    }

    private static bool TryGetDecorationEvidenceHandles(
        RecordedCommandState state,
        ShaderContainer container,
        out ulong materialHandle,
        out ulong constantHandle)
    {
        materialHandle = 0;
        constantHandle = 0;

        if (!TryDecodeDecorationBindingPlan(
                container: container,
                plan: out var plan)
            || plan == null
            || !state.Graphics.Tables.TryGetValue(
                key: plan.Slot,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - (uint)sizeof(ConstantDescriptor)
            || Math.Max(
                val1: plan.MaterialOffset,
                val2: plan.ConstantOffset)
            > (ulong)nint.MaxValue - table - (uint)sizeof(ConstantDescriptor))
        {
            return false;
        }

        materialHandle = table + plan.MaterialOffset;
        constantHandle = table + plan.ConstantOffset;

        return true;
    }

    private static bool TryReadDecorationEvidenceBytes(
        ulong address,
        Span<byte> destination)
    {
        if (address == 0 || address > (ulong)nint.MaxValue - (uint)destination.Length)
        {
            return false;
        }

        lock (GpuWritableBackingGate)
        {
            return !_gpuWritableBackingHistoryIncomplete
                && !HasGpuWritableBackingOverlap(
                    address: address,
                    bytes: (ulong)destination.Length)
                && TryReadGuestMemory(
                    address: address,
                    destination: destination);
        }
    }

    private static void WriteDecorationTextureCandidate(
        TextWriter report,
        RecordedCommandState state,
        string passName,
        uint index)
    {
        const uint shaderResourceHeapKind = 0;

        foreach (var value in state.Heaps)
        {
            if (!IsDescriptorHeap(value: value))
            {
                continue;
            }

            var heap = (DescriptorHeapObject*)value;
            var offset = (ulong)index * DescriptorStride(kind: shaderResourceHeapKind);

            if (heap->Description.Kind != shaderResourceHeapKind
                || index >= heap->Description.Count
                || heap->Start == 0
                || offset > ulong.MaxValue - heap->Start)
            {
                continue;
            }

            var address = heap->Start + offset;

            if (!TryReadMappingRecord(
                    address: address,
                    result: out DescriptorToken token)
                || token.Tag != DescriptorTag)
            {
                report.WriteLine(
                    value:
                    $"[graphics] {passName} texture candidate: index={index}, heap=0x{heap->Start:X}, unresolved token.");

                continue;
            }

            DescriptorMetadata? descriptor;

            lock (DescriptorGate)
            {
                _ = DescriptorRecords.TryGetValue(
                    key: token.Id,
                    value: out descriptor);
            }

            if (descriptor == null || descriptor.Kind != token.Kind)
            {
                continue;
            }

            var bytes = descriptor.Description is { Length: <= 64 } view
                ? Convert.ToHexString(inArray: view)
                : "none";

            var backing = descriptor.Extra is { Length: <= 56 } extra
                ? Convert.ToHexString(inArray: extra)
                : "none";

            report.WriteLine(
                value: $"[graphics] {passName} texture candidate: index={index}, heap=0x{heap->Start:X}, "
                + $"kind={token.Kind}, token={token.Id}, generation={descriptor.ResourceGeneration}, "
                + $"view={bytes}, placedResource={backing}.");
        }
    }
}
