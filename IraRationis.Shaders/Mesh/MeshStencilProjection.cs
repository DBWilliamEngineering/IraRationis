/*
 * @file MeshStencilProjection.cs
 * @description Lowers the verified mesh position path to clip-space coordinates.
 * @author Damon William
 * @date 2026-11-29
 * @details Derived from native program FBCE8120 at 0x012C-0x03AC,
 * 0x03CC-0x04C8 and 0x06A0-0x06B4. This is a stencil-only projection
 * contract, not a complete mesh or material shader translator.
 */

using System.Buffers.Binary;
using System.Numerics;

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshStencilProjection(
    uint UvSelector,
    Vector3 RowX,
    Vector3 RowY,
    Vector2 Bias,
    float UvScale)
{
    private const int MaterialRecordBytes = 304;
    private const int MaterialFlagsOffset = 80;
    public const int ConstantBytes = 144;

    // Logical buffer lengths are validated separately from host allocation size.
    // Raw SRVs require a four-byte aligned/padded backing; the caller owns it.
    public const int HostConstantBytes = 64;

    // The observed contract selects the same UV for both exported coordinates.
    // Refuse material branches that require additional texture/attribute semantics.
    public static bool TryCreate(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> header, out MeshStencilProjection projection)
    {
        return TryCreate(constants, materials, header, out projection, out _);
    }

    public static bool TryCreate(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> header, out MeshStencilProjection projection, out string? reason)
    {
        projection = default;
        reason = null;

        if (constants.Length != ConstantBytes || header.Length < MeshVertexStreams.HeaderBytes)
        {
            reason = "projection constant or vertex header length invalid";

            return false;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(constants);

        if (!MeshUvSelection.TryRead(constants, out var selection))
        {
            reason = "projection or material UV selector outside verified range";

            return false;
        }

        if ((ulong)count * MaterialRecordBytes > (ulong)materials.Length)
        {
            reason = $"projection material range invalid: count={count}; bytes={materials.Length}";

            return false;
        }

        for (var index = 0U; index < count; index++)
        {
            var flags = BinaryPrimitives.ReadUInt32LittleEndian(
                materials[(int)(index * MaterialRecordBytes + MaterialFlagsOffset)..]);

            if ((flags & 0x42U) != 0)
            {
                reason = $"unsupported projection material branch: index={index}; flags=0x{flags:X8}";

                return false;
            }
        }

        var rowX =
            new Vector3(ReadFloat(constants, 4), ReadFloat(constants, 8), ReadFloat(constants, 12));
        var rowY =
            new Vector3(ReadFloat(constants, 20), ReadFloat(constants, 24), ReadFloat(constants, 28));

        var bias = new Vector2(ReadFloat(constants, 0x84), ReadFloat(constants, 0x88));

        var scale = MeshVertexStreams.ReadUvScale(header);

        if (!float.IsFinite(rowX.X) || !float.IsFinite(rowX.Y) || !float.IsFinite(rowX.Z) ||
            !float.IsFinite(rowY.X) || !float.IsFinite(rowY.Y) || !float.IsFinite(rowY.Z) ||
            !float.IsFinite(bias.X) || !float.IsFinite(bias.Y) || !float.IsFinite(scale))
        {
            reason = "projection transform contains a non-finite coefficient";

            return false;
        }

        projection = new MeshStencilProjection(selection.ProjectedSelector, rowX, rowY, bias, scale);

        return true;
    }

    public bool TryProject(ReadOnlySpan<byte> stream, MeshVertexStream descriptor, uint reference,
        out Vector4 position)
    {
        position = default;

        if (!TryProjectUv(stream, descriptor, reference, out var uv))
        {
            return false;
        }

        position = GetClipPosition(uv);

        return float.IsFinite(position.X) && float.IsFinite(position.Y);
    }

    internal static Vector4 GetClipPosition(Vector2 uv)
    {
        return new Vector4((uv.X - 0.5f) * 2.0f, (uv.Y - 0.5f) * -2.0f, 0.0f, 1.0f);
    }

    internal bool TryProjectUv(ReadOnlySpan<byte> stream, MeshVertexStream descriptor, uint reference, out Vector2 uv)
    {
        uv = default;

        if (!TryReadUv(stream, descriptor, reference, UvScale, out var input))
        {
            return false;
        }

        var biased = input + Bias;

        var x = MathF.FusedMultiplyAdd(RowX.Y, biased.Y, MathF.FusedMultiplyAdd(RowX.X, biased.X, RowX.Z));
        var y = MathF.FusedMultiplyAdd(RowY.Y, biased.Y, MathF.FusedMultiplyAdd(RowY.X, biased.X, RowY.Z));

        uv = new Vector2(x, y);

        return float.IsFinite(x) && float.IsFinite(y);
    }

    internal static bool TryReadUv(ReadOnlySpan<byte> stream, MeshVertexStream descriptor, uint reference, float scale,
        out Vector2 uv)
    {
        uv = default;

        var offset = (ulong)reference * descriptor.Stride;

        return descriptor.ElementBytes == (descriptor.Format == 2 ? 8 : 4) &&
               offset <= (ulong)stream.Length && (uint)descriptor.ElementBytes <= (ulong)stream.Length - offset &&
               MeshVertexStreams.TryDecodeUv(stream[(int)offset..], descriptor.Format, scale, out uv);
    }

    public bool TryWriteHostConstants(MeshVertexStream descriptor, int groups, Span<byte> destination)
    {
        if (destination.Length < HostConstantBytes || groups is < 1 or > 65535 ||
            descriptor.ElementBytes != (descriptor.Format == 2 ? 8 : 4) ||
            (descriptor.Stride & 3U) != 0)
        {
            return false;
        }

        destination[..HostConstantBytes].Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(destination, descriptor.Format);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], descriptor.Stride);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], UvScale);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], (uint)groups);

        WriteRow(destination[16..], RowX);
        WriteRow(destination[32..], RowY);

        BinaryPrimitives.WriteSingleLittleEndian(destination[48..], Bias.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[52..], Bias.Y);

        return true;
    }

    public bool TryValidateVertices(ReadOnlySpan<byte> meshlets, ReadOnlySpan<byte> stream,
        MeshVertexStream descriptor, int dispatchGroups)
    {
        if (dispatchGroups is < 1 or > 65535 || !MeshletBuffer.TryGetGroupCount(meshlets, out var groups) ||
            groups != dispatchGroups)
        {
            return false;
        }

        for (var group = 0; group < groups; group++)
        {
            if (!MeshletBuffer.TryGetRange(meshlets, group, out var range))
            {
                return false;
            }

            for (var lane = 0; lane < range.VertexCount; lane++)
            {
                var reference =
                    BinaryPrimitives.ReadUInt16LittleEndian(
                        meshlets[(range.VertexReferenceOffset + lane * sizeof(ushort))..]);

                if (!TryProject(stream, descriptor, reference, out _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void WriteRow(Span<byte> bytes, Vector3 row)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes, row.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..], row.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], row.Z);
    }

    public static void VerifyContract()
    {
        Span<byte> constants = stackalloc byte[ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];
        Span<byte> materials = stackalloc byte[MaterialRecordBytes];
        Span<byte> element = stackalloc byte[8];

        constants.Clear();
        header.Clear();
        materials.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(constants, 1);
        BinaryPrimitives.WriteSingleLittleEndian(constants[4..], 1);
        BinaryPrimitives.WriteSingleLittleEndian(constants[24..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(constants[0x70..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(constants[0x74..], 1);
        BinaryPrimitives.WriteSingleLittleEndian(header[0x7C..], 4);
        BinaryPrimitives.WriteSingleLittleEndian(element, 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(element[4..], 0.75f);

        if (!TryCreate(constants, materials, header, out var projection) || projection.UvSelector != 1 ||
            !projection.TryProject(element, new MeshVertexStream(0x10, 2, 8, 0, 8), 0, out var point) ||
            point != new Vector4(-0.5f, -0.5f, 0, 1) ||
            projection.TryProject(element[..7], new MeshVertexStream(0x10, 2, 8, 0, 8), 0, out _))
        {
            throw new InvalidOperationException("Mesh stencil projection contract failed.");
        }

        Span<byte> hostConstants = stackalloc byte[HostConstantBytes];

        if (!projection.TryWriteHostConstants(new MeshVertexStream(0x10, 2, 8, 0, 8), 92, hostConstants) ||
            BinaryPrimitives.ReadUInt32LittleEndian(hostConstants[12..]) != 92 ||
            ReadFloat(hostConstants, 16) != 1 || ReadFloat(hostConstants, 36) != 1 ||
            projection.TryWriteHostConstants(new MeshVertexStream(0x10, 2, 8, 0, 8), 65536, hostConstants))
        {
            throw new InvalidOperationException("Mesh stencil host constants contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(constants[0x88..], float.NaN);

        if (TryCreate(constants, materials, header, out _, out var failure) || failure == null)
        {
            throw new InvalidOperationException("Mesh stencil projection accepted non-finite bias.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(constants[0x88..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(materials[MaterialFlagsOffset..], 2);

        if (TryCreate(constants, materials, header, out _))
        {
            throw new InvalidOperationException("Mesh stencil projection accepted an unimplemented material branch.");
        }
    }

    private static float ReadFloat(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
    }
}
