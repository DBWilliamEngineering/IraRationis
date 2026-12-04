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

    public static bool TryGetPipelineIndex(byte writeMask, out int index)
    {
        index = 0;

        if (!BitOperations.IsPow2((uint)writeMask))
        {
            return false;
        }

        index = BitOperations.TrailingZeroCount((uint)writeMask);

        return true;
    }

    public static bool TryReadWriteMask(ReadOnlySpan<byte> state, out byte writeMask)
    {
        writeMask = 0;

        if (state.Length != StateBytes || ReadWord(state, 0) != DepthStencilStateKind ||
            ReadWord(state, 4) != 0 || ReadWord(state, 8) != 0 || ReadWord(state, 12) != Always ||
            ReadWord(state, 16) != 1 || state[StencilReadMaskOffset] != byte.MaxValue ||
            ReadWord(state, DepthBoundsOffset) != 0 ||
            !TryGetPipelineIndex(state[StencilWriteMaskOffset], out _))
        {
            return false;
        }

        for (var face = FirstFaceOffset; face < DepthBoundsOffset; face += FaceBytes)
        {
            if (ReadWord(state, face) != Keep || ReadWord(state, face + 4) != Keep ||
                ReadWord(state, face + 8) != Replace || ReadWord(state, face + 12) != Always)
            {
                return false;
            }
        }

        writeMask = state[StencilWriteMaskOffset];

        return true;
    }

    public static void Verify()
    {
        // Author a state matching the observed contract; padding is not semantic.
        Span<byte> state = stackalloc byte[StateBytes];
        state.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(state, DepthStencilStateKind);
        BinaryPrimitives.WriteUInt32LittleEndian(state[12..], Always);
        BinaryPrimitives.WriteUInt32LittleEndian(state[16..], 1);
        state[StencilReadMaskOffset] = byte.MaxValue;

        for (var face = FirstFaceOffset; face < DepthBoundsOffset; face += FaceBytes)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(state[face..], Keep);
            BinaryPrimitives.WriteUInt32LittleEndian(state[(face + 4)..], Keep);
            BinaryPrimitives.WriteUInt32LittleEndian(state[(face + 8)..], Replace);
            BinaryPrimitives.WriteUInt32LittleEndian(state[(face + 12)..], Always);
        }

        for (var value = 0; value <= byte.MaxValue; value++)
        {
            var mask = (byte)value;
            state[StencilWriteMaskOffset] = mask;
            var expected = value != 0 && (value & (value - 1)) == 0;
            var admitted = TryReadWriteMask(state, out var resolved);

            if (admitted != expected || TryGetPipelineIndex(mask, out var index) != expected ||
                (admitted && (resolved != mask || index >= BitCount || (1U << index) != mask)))
            {
                throw new InvalidOperationException($"Mesh stencil mask 0x{mask:X2} admission contract failed.");
            }
        }

        state[StencilWriteMaskOffset] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(state[4..], 1);

        if (TryReadWriteMask(state, out _) || TryReadWriteMask(state[..^1], out _))
        {
            throw new InvalidOperationException("Mesh stencil invalid depth or extent was admitted.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(state[4..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(state[(FirstFaceOffset + FaceBytes + 8)..], Keep);

        if (TryReadWriteMask(state, out _))
        {
            throw new InvalidOperationException("Mesh stencil invalid back-face operation was admitted.");
        }
    }

    private static uint ReadWord(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }
}
