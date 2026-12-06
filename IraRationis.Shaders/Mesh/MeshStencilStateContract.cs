// /*
//  * @file MeshStencilStateContract.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshStencilStateContract.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file MeshStencilStateContract.cs
 * @description Validates the depth-disabled stencil-replace contract for diagnostic mesh passes.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using System.Numerics;

namespace IraRationis.Shaders.Mesh;

public static class MeshStencilStateContract
{
    public const int BitCount = 8;

    private const int StateBytes = 64;

    private const uint DepthStencilStateKind = 21;

    private const int StencilReadMaskOffset = 20;

    private const int StencilWriteMaskOffset = 21;

    private const int FirstFaceOffset = 24;

    private const int FaceBytes = 16;

    private const int DepthBoundsOffset = 56;

    private const uint Keep = 1;

    private const uint Replace = 3;

    private const uint Always = 8;

    public static bool TryGetPipelineIndex(
        byte writeMask,
        out int index)
    {
        index = 0;

        if (!BitOperations.IsPow2(value: (uint)writeMask))
        {
            return false;
        }

        index = BitOperations.TrailingZeroCount(value: (uint)writeMask);

        return true;
    }

    public static bool TryReadWriteMask(
        ReadOnlySpan<byte> state,
        out byte writeMask)
    {
        writeMask = 0;

        if (state.Length != StateBytes
            || ReadWord(
                bytes: state,
                offset: 0)
            != DepthStencilStateKind
            || ReadWord(
                bytes: state,
                offset: 4)
            != 0
            || ReadWord(
                bytes: state,
                offset: 8)
            != 0
            || ReadWord(
                bytes: state,
                offset: 12)
            != Always
            || ReadWord(
                bytes: state,
                offset: 16)
            != 1
            || state[index: StencilReadMaskOffset] != byte.MaxValue
            || ReadWord(
                bytes: state,
                offset: DepthBoundsOffset)
            != 0
            || !TryGetPipelineIndex(
                writeMask: state[index: StencilWriteMaskOffset],
                index: out var _))
        {
            return false;
        }

        for (var face = FirstFaceOffset; face < DepthBoundsOffset; face += FaceBytes)
        {
            if (ReadWord(
                    bytes: state,
                    offset: face)
                != Keep
                || ReadWord(
                    bytes: state,
                    offset: face + 4)
                != Keep
                || ReadWord(
                    bytes: state,
                    offset: face + 8)
                != Replace
                || ReadWord(
                    bytes: state,
                    offset: face + 12)
                != Always)
            {
                return false;
            }
        }

        writeMask = state[index: StencilWriteMaskOffset];

        return true;
    }

    public static void Verify()
    {
        // Author a state matching the observed contract; padding is not semantic.
        Span<byte> state = stackalloc byte[StateBytes];
        state.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state,
            value: DepthStencilStateKind);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state[12..],
            value: Always);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state[16..],
            value: 1);

        state[index: StencilReadMaskOffset] = byte.MaxValue;

        for (var face = FirstFaceOffset; face < DepthBoundsOffset; face += FaceBytes)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: state[face..],
                value: Keep);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: state[(face + 4)..],
                value: Keep);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: state[(face + 8)..],
                value: Replace);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: state[(face + 12)..],
                value: Always);
        }

        for (var value = 0; value <= byte.MaxValue; value++)
        {
            var mask = (byte)value;
            state[index: StencilWriteMaskOffset] = mask;
            var expected = value != 0 && (value & (value - 1)) == 0;

            var admitted = TryReadWriteMask(
                state: state,
                writeMask: out var resolved);

            if (admitted != expected
                || TryGetPipelineIndex(
                    writeMask: mask,
                    index: out var index)
                != expected
                || (admitted && (resolved != mask || index >= BitCount || 1U << index != mask)))
            {
                throw new InvalidOperationException(
                    message: $"Mesh stencil mask 0x{mask:X2} admission contract failed.");
            }
        }

        state[index: StencilWriteMaskOffset] = 1;

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state[4..],
            value: 1);

        if (TryReadWriteMask(
                state: state,
                writeMask: out var _)
            || TryReadWriteMask(
                state: state[..^1],
                writeMask: out var _))
        {
            throw new InvalidOperationException(message: "Mesh stencil invalid depth or extent was admitted.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state[4..],
            value: 0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: state[(FirstFaceOffset + FaceBytes + 8)..],
            value: Keep);

        if (TryReadWriteMask(
                state: state,
                writeMask: out var _))
        {
            throw new InvalidOperationException(message: "Mesh stencil invalid back-face operation was admitted.");
        }
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }
}
