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

        Console.WriteLine("Cached pipeline output layout and compute group metadata contracts passed.");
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

        metadata[TargetFormatsOffset] = Rgba8Unorm;
        metadata[DepthFormatOffset] = D32FloatS8;
        metadata[TargetCountOffset] = 1;
        metadata[TopologyOffset] = TriangleTopology | RectangleModifier;
        metadata[SampleCountOffset] = 1;

        BinaryPrimitives.WriteUInt32LittleEndian(metadata[SampleMaskOffset..], uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[VertexTableSizeOffset..], (uint)tableBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[VertexTableOffset..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[FirstVertexElementOffset..], (uint)semantic.Length);

        const int nameOffset = FirstVertexElementOffset + sizeof(uint);

        semantic.CopyTo(metadata[nameOffset..]);

        BinaryPrimitives.WriteUInt32LittleEndian(metadata[(nameOffset + semantic.Length + sizeof(uint))..], Rg32Float);

        if (!CachedGraphicsOutputReader.TryRead(metadata, out var layout) || layout.RenderTargetFormats.Length != 1 ||
            layout.RenderTargetFormats.Span[0] != Rgba8Unorm || layout.DepthFormat != D32FloatS8 ||
            layout.Topology != TriangleTopology || layout.TopologyModifiers != RectangleModifier ||
            layout.SampleMask != uint.MaxValue || layout.SampleCount != 1 ||
            layout.VertexInputs is not [{ Name: "POSITION", Format: Rg32Float }])
        {
            throw new InvalidOperationException(
                "Cached graphics metadata did not preserve the authored pipeline layout.");
        }

        metadata[TargetFormatsOffset + 1] = Rgba8Unorm;

        if (CachedGraphicsOutputReader.TryRead(metadata, out _))
        {
            throw new InvalidOperationException("Cached graphics metadata accepted a format outside the target count.");
        }

        metadata[TargetFormatsOffset + 1] = 0;
        metadata[nameOffset + semantic.Length - 1] = (byte)'!';

        if (CachedGraphicsOutputReader.TryRead(metadata, out _) ||
            CachedGraphicsOutputReader.TryRead(metadata[..(unpaddedBytes - 1)], out _))
        {
            throw new InvalidOperationException("Cached graphics metadata accepted an incomplete vertex element.");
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

        BinaryPrimitives.WriteUInt32LittleEndian(metadata, stateVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata[sizeof(uint)..], stateLayout);

        var group = metadata[workgroupOffset..];

        BinaryPrimitives.WriteUInt16LittleEndian(group, 32);
        BinaryPrimitives.WriteUInt16LittleEndian(group[sizeof(ushort)..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(group[(2 * sizeof(ushort))..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(group[(3 * sizeof(ushort))..], wave32);

        if (!CachedComputeDispatchLayout.TryRead(metadata, out var dispatch) ||
            dispatch is not { ThreadsX: 32, ThreadsY: 1, ThreadsZ: 1, Wave32: true })
        {
            throw new InvalidOperationException(
                "Cached compute metadata did not preserve the authored dispatch shape.");
        }

        BinaryPrimitives.WriteUInt16LittleEndian(group[(2 * sizeof(ushort))..], ushort.MaxValue);

        if (CachedComputeDispatchLayout.TryRead(metadata, out _))
        {
            throw new InvalidOperationException("Cached compute metadata accepted an oversized group.");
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
            BinaryPrimitives.WriteUInt32LittleEndian(root[(index * sizeof(uint))..], words[index]);
        }

        if (!CachedLutRootLayout.MatchesSignature(root) || CachedLutRootLayout.MatchesSignature(root[..^1]))
        {
            throw new InvalidOperationException(
                "Cached LUT root tables did not preserve their validated range bounds.");
        }
    }
}
