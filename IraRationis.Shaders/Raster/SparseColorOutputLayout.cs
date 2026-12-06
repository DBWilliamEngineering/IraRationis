// /*
//  * @file SparseColorOutputLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\SparseColorOutputLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file SparseColorOutputLayout.cs
 * @description Resolves which bound color targets a pixel shader can write.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public readonly record struct SparseColorOutputLayout(
    int BoundSlots,
    byte ShaderOutputs,
    byte WritableOutputs)
{
    private const int MaximumTargets = 8;

    private const int SignatureHeaderBytes = 8;

    private const int SignatureRecordBytes = 32;

    private const int BlendTargetBytes = 40;

    private const int BlendTargetStart = 12;

    private const int ColorMaskOffset = 36;

    private const int FormatRecordBytes = 40;

    private const int BlendRecordBytes = 336;

    private const byte AllColorComponents = 0xF;

    private const uint RenderTargetSystemValue = 64;

    private const uint FloatComponentType = 3;

    public static bool TryRead(
        ReadOnlySpan<byte> signature,
        ReadOnlySpan<byte> blend,
        ReadOnlySpan<byte> formats,
        out SparseColorOutputLayout layout,
        bool requireFullWrites = false)
    {
        const uint blendRecordKind = 8;
        const uint formatRecordKind = 15;
        layout = default(SparseColorOutputLayout);

        if (formats.Length != FormatRecordBytes
            || Read(
                bytes: formats,
                offset: 0)
            != formatRecordKind
            || blend.Length != BlendRecordBytes
            || Read(
                bytes: blend,
                offset: 0)
            != blendRecordKind
            || Read(
                bytes: blend,
                offset: 4)
            != 0
            || Read(
                bytes: blend,
                offset: 8)
            != 1
            || !TryReadOutputSlots(
                signature: signature,
                slots: out var outputs))
        {
            return false;
        }

        var boundSlots = Read(
            bytes: formats,
            offset: FormatRecordBytes - sizeof(uint));

        if (boundSlots is 0 or > MaximumTargets || outputs >> (int)boundSlots != 0)
        {
            return false;
        }

        byte writable = 0;

        for (var slot = 0; slot < boundSlots; slot++)
        {
            var target = BlendTargetStart + slot * BlendTargetBytes;
            var components = blend[index: target + ColorMaskOffset];

            if (Read(
                    bytes: blend,
                    offset: target)
                != 0
                || Read(
                    bytes: blend,
                    offset: target + sizeof(uint))
                != 0
                || (components & ~AllColorComponents) != 0
                || (requireFullWrites && components is not (0 or AllColorComponents)))
            {
                return false;
            }

            if (components != 0)
            {
                if (Read(
                        bytes: formats,
                        offset: sizeof(uint) * (slot + 1))
                    == 0)
                {
                    return false;
                }

                writable |= (byte)(1 << slot);
            }
        }

        if (writable == 0 || (writable & outputs) != writable)
        {
            return false;
        }

        layout = new SparseColorOutputLayout(
            BoundSlots: (int)boundSlots,
            ShaderOutputs: outputs,
            WritableOutputs: writable);

        return true;
    }

    private static bool TryReadOutputSlots(
        ReadOnlySpan<byte> signature,
        out byte slots)
    {
        slots = 0;

        if (signature.Length < SignatureHeaderBytes
            || Read(
                bytes: signature,
                offset: sizeof(uint))
            != SignatureHeaderBytes)
        {
            return false;
        }

        var count = Read(
            bytes: signature,
            offset: 0);

        if (count is 0 or > MaximumTargets)
        {
            return false;
        }

        var tableEnd = SignatureHeaderBytes + (int)count * SignatureRecordBytes;

        if (tableEnd > signature.Length)
        {
            return false;
        }

        for (var index = 0; index < count; index++)
        {
            var entry =
                signature.Slice(
                    start: SignatureHeaderBytes + index * SignatureRecordBytes,
                    length: SignatureRecordBytes);

            var name = Read(
                bytes: entry,
                offset: 4);

            var semanticIndex = Read(
                bytes: entry,
                offset: 8);

            var register = Read(
                bytes: entry,
                offset: 20);

            var slotMask = register < MaximumTargets
                ? 1 << (int)register
                : 0;

            var targetName = "SV_Target\0"u8;

            if (name < tableEnd
                || name > signature.Length - targetName.Length
                || !signature
                    .Slice(
                        start: (int)name,
                        length: targetName.Length)
                    .SequenceEqual(other: targetName)
                || Read(
                    bytes: entry,
                    offset: 0)
                != 0
                || Read(
                    bytes: entry,
                    offset: 12)
                != RenderTargetSystemValue
                || Read(
                    bytes: entry,
                    offset: 16)
                != FloatComponentType
                || semanticIndex != register
                || entry[index: 24] != AllColorComponents
                || slotMask == 0
                || (slots & slotMask) != 0)
            {
                return false;
            }

            slots |= (byte)slotMask;
        }

        return true;
    }

    private static uint Read(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }
}
