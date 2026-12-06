// /*
//  * @file CachedPipelineStateContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\CachedPipelineStateContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file CachedPipelineStateContracts.cs
 * @description Verifies render-target, packed vertex input and compute group metadata bounds.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class CachedPipelineStateContracts
{
    private const int VertexTableOffset = 0x4C;

    private const int FirstVertexElementOffset = 0x50;

    private const int VertexTableSizeOffset = 0x38;

    private const int TargetFormatsOffset = 0x10;

    private const int SampleMaskOffset = 0x1C;

    private const int DepthFormatOffset = 0x24;

    private const int TargetCountOffset = 0x25;

    private const int TopologyOffset = 0x26;

    private const int SampleCountOffset = 0x28;

    private const byte Rgba8Unorm = 28;

    private const byte D32FloatS8 = 20;

    private const byte TriangleTopology = 3;

    private const byte RectangleModifier = 0x10;

    private const uint Rg32Float = 16;

    internal static void Run()
    {
        VerifyGraphicsOutputs();
        VerifyComputeDispatch();
        VerifyCachedLutRoot();

        Console.WriteLine(value: "Cached pipeline output layout and compute group metadata contracts passed.");
    }

    private static void VerifyGraphicsOutputs()
    {
        var semantic = "POSITION\0"u8;

        const int fieldsBytes = 6 * sizeof(uint);

        var tableBytes = 2 * sizeof(uint) + semantic.Length + fieldsBytes;
        var unpaddedBytes = VertexTableOffset + tableBytes;
        var paddedBytes = (unpaddedBytes + 3) & ~3;

        Span<byte> metadata = stackalloc byte[paddedBytes];

        metadata.Clear();

        metadata[index: TargetFormatsOffset] = Rgba8Unorm;
        metadata[index: DepthFormatOffset] = D32FloatS8;
        metadata[index: TargetCountOffset] = 1;
        metadata[index: TopologyOffset] = TriangleTopology | RectangleModifier;
        metadata[index: SampleCountOffset] = 1;

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[SampleMaskOffset..],
            value: uint.MaxValue);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[VertexTableSizeOffset..],
            value: (uint)tableBytes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[VertexTableOffset..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[FirstVertexElementOffset..],
            value: (uint)semantic.Length);

        const int nameOffset = FirstVertexElementOffset + sizeof(uint);

        semantic.CopyTo(destination: metadata[nameOffset..]);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[(nameOffset + semantic.Length + sizeof(uint))..],
            value: Rg32Float);

        if (!CachedGraphicsOutputReader.TryRead(
                metadata: metadata,
                layout: out var layout)
            || layout.RenderTargetFormats.Length != 1
            || layout.RenderTargetFormats.Span[index: 0] != Rgba8Unorm
            || layout.DepthFormat != D32FloatS8
            || layout.Topology != TriangleTopology
            || layout.TopologyModifiers != RectangleModifier
            || layout.SampleMask != uint.MaxValue
            || layout.SampleCount != 1
            || layout.VertexInputs is not [{ Name: "POSITION", Format: Rg32Float }])
        {
            throw new InvalidOperationException(
                message: "Cached graphics metadata did not preserve the authored pipeline layout.");
        }

        metadata[index: TargetFormatsOffset + 1] = Rgba8Unorm;

        if (CachedGraphicsOutputReader.TryRead(
                metadata: metadata,
                layout: out var _))
        {
            throw new InvalidOperationException(
                message: "Cached graphics metadata accepted a format outside the target count.");
        }

        metadata[index: TargetFormatsOffset + 1] = 0;
        metadata[index: nameOffset + semantic.Length - 1] = (byte)'!';

        if (CachedGraphicsOutputReader.TryRead(
                metadata: metadata,
                layout: out var _)
            || CachedGraphicsOutputReader.TryRead(
                metadata: metadata[..(unpaddedBytes - 1)],
                layout: out var _))
        {
            throw new InvalidOperationException(
                message: "Cached graphics metadata accepted an incomplete vertex element.");
        }
    }

    private static void VerifyComputeDispatch()
    {
        const int workgroupOffset = 0x0C;
        const uint stateVersion = 0x4005CF00;
        const uint stateLayout = 0x6C090102;
        const ushort wave32 = 0x10;

        Span<byte> metadata = stackalloc byte[28];

        metadata.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata,
            value: stateVersion);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: metadata[sizeof(uint)..],
            value: stateLayout);

        var group = metadata[workgroupOffset..];

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: group,
            value: 32);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: group[sizeof(ushort)..],
            value: 1);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: group[(2 * sizeof(ushort))..],
            value: 1);

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: group[(3 * sizeof(ushort))..],
            value: wave32);

        if (!CachedComputeDispatchLayout.TryRead(
                state: metadata,
                dispatch: out var dispatch)
            || dispatch is not { ThreadsX: 32, ThreadsY: 1, ThreadsZ: 1, Wave32: true })
        {
            throw new InvalidOperationException(
                message: "Cached compute metadata did not preserve the authored dispatch shape.");
        }

        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: group[(2 * sizeof(ushort))..],
            value: ushort.MaxValue);

        if (CachedComputeDispatchLayout.TryRead(
                state: metadata,
                dispatch: out var _))
        {
            throw new InvalidOperationException(message: "Cached compute metadata accepted an oversized group.");
        }
    }

    private static void VerifyCachedLutRoot()
    {
        // Version 1.1, two all-stage tables, one 24-byte range in each table.
        ReadOnlySpan<uint> words =
        [
            2, 2, 24, 0, 112, 0,
            0, 0, 48, 0, 0, 56,
            1, 64, 1, 88,
            0, 1, 23, 0, 1, uint.MaxValue,
            1, 1, 6, 1, 1, uint.MaxValue
        ];

        Span<byte> root = stackalloc byte[words.Length * sizeof(uint)];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: root[(index * sizeof(uint))..],
                value: words[index: index]);
        }

        if (!CachedLutRootLayout.MatchesSignature(signature: root)
            || CachedLutRootLayout.MatchesSignature(signature: root[..^1]))
        {
            throw new InvalidOperationException(
                message: "Cached LUT root tables did not preserve their validated range bounds.");
        }
    }
}
