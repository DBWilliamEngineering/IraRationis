// /*
//  * @file MeshStencilProjection.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshStencilProjection.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
    public static bool TryCreate(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> header,
        out MeshStencilProjection projection)
    {
        return TryCreate(
            constants: constants,
            materials: materials,
            header: header,
            projection: out projection,
            reason: out var _);
    }

    public static bool TryCreate(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> header,
        out MeshStencilProjection projection,
        out string? reason)
    {
        projection = default(MeshStencilProjection);
        reason = null;

        if (constants.Length != ConstantBytes || header.Length < MeshVertexStreams.HeaderBytes)
        {
            reason = "projection constant or vertex header length invalid";

            return false;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(source: constants);

        if (!MeshUvSelection.TryRead(
                constants: constants,
                selection: out var selection))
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
                source: materials[(int)(index * MaterialRecordBytes + MaterialFlagsOffset)..]);

            if ((flags & 0x42U) != 0)
            {
                reason = $"unsupported projection material branch: index={index}; flags=0x{flags:X8}";

                return false;
            }
        }

        var rowX =
            new Vector3(
                x: ReadFloat(
                    bytes: constants,
                    offset: 4),
                y: ReadFloat(
                    bytes: constants,
                    offset: 8),
                z: ReadFloat(
                    bytes: constants,
                    offset: 12));

        var rowY =
            new Vector3(
                x: ReadFloat(
                    bytes: constants,
                    offset: 20),
                y: ReadFloat(
                    bytes: constants,
                    offset: 24),
                z: ReadFloat(
                    bytes: constants,
                    offset: 28));

        var bias = new Vector2(
            x: ReadFloat(
                bytes: constants,
                offset: 0x84),
            y: ReadFloat(
                bytes: constants,
                offset: 0x88));

        var scale = MeshVertexStreams.ReadUvScale(header: header);

        if (!float.IsFinite(f: rowX.X)
            || !float.IsFinite(f: rowX.Y)
            || !float.IsFinite(f: rowX.Z)
            || !float.IsFinite(f: rowY.X)
            || !float.IsFinite(f: rowY.Y)
            || !float.IsFinite(f: rowY.Z)
            || !float.IsFinite(f: bias.X)
            || !float.IsFinite(f: bias.Y)
            || !float.IsFinite(f: scale))
        {
            reason = "projection transform contains a non-finite coefficient";

            return false;
        }

        projection = new MeshStencilProjection(
            UvSelector: selection.ProjectedSelector,
            RowX: rowX,
            RowY: rowY,
            Bias: bias,
            UvScale: scale);

        return true;
    }

    public bool TryProject(
        ReadOnlySpan<byte> stream,
        MeshVertexStream descriptor,
        uint reference,
        out Vector4 position)
    {
        position = default(Vector4);

        if (!TryProjectUv(
                stream: stream,
                descriptor: descriptor,
                reference: reference,
                uv: out var uv))
        {
            return false;
        }

        position = GetClipPosition(uv: uv);

        return float.IsFinite(f: position.X) && float.IsFinite(f: position.Y);
    }

    internal static Vector4 GetClipPosition(
        Vector2 uv)
    {
        return new Vector4(
            x: (uv.X - 0.5f) * 2.0f,
            y: (uv.Y - 0.5f) * -2.0f,
            z: 0.0f,
            w: 1.0f);
    }

    internal bool TryProjectUv(
        ReadOnlySpan<byte> stream,
        MeshVertexStream descriptor,
        uint reference,
        out Vector2 uv)
    {
        uv = default(Vector2);

        if (!TryReadUv(
                stream: stream,
                descriptor: descriptor,
                reference: reference,
                scale: UvScale,
                uv: out var input))
        {
            return false;
        }

        var biased = input + Bias;

        var x = MathF.FusedMultiplyAdd(
            x: RowX.Y,
            y: biased.Y,
            z: MathF.FusedMultiplyAdd(
                x: RowX.X,
                y: biased.X,
                z: RowX.Z));

        var y = MathF.FusedMultiplyAdd(
            x: RowY.Y,
            y: biased.Y,
            z: MathF.FusedMultiplyAdd(
                x: RowY.X,
                y: biased.X,
                z: RowY.Z));

        uv = new Vector2(
            x: x,
            y: y);

        return float.IsFinite(f: x) && float.IsFinite(f: y);
    }

    internal static bool TryReadUv(
        ReadOnlySpan<byte> stream,
        MeshVertexStream descriptor,
        uint reference,
        float scale,
        out Vector2 uv)
    {
        uv = default(Vector2);

        var offset = (ulong)reference * descriptor.Stride;

        return descriptor.ElementBytes
            == (descriptor.Format == 2
                ? 8
                : 4)
            && offset <= (ulong)stream.Length
            && (uint)descriptor.ElementBytes <= (ulong)stream.Length - offset
            && MeshVertexStreams.TryDecodeUv(
                element: stream[(int)offset..],
                format: descriptor.Format,
                scale: scale,
                value: out uv);
    }

    public bool TryWriteHostConstants(
        MeshVertexStream descriptor,
        int groups,
        Span<byte> destination)
    {
        if (destination.Length < HostConstantBytes
            || groups is < 1 or > 65535
            || descriptor.ElementBytes
            != (descriptor.Format == 2
                ? 8
                : 4)
            || (descriptor.Stride & 3U) != 0)
        {
            return false;
        }

        destination[..HostConstantBytes]
            .Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: destination,
            value: descriptor.Format);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: destination[4..],
            value: descriptor.Stride);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: destination[8..],
            value: UvScale);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: destination[12..],
            value: (uint)groups);

        WriteRow(
            bytes: destination[16..],
            row: RowX);

        WriteRow(
            bytes: destination[32..],
            row: RowY);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: destination[48..],
            value: Bias.X);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: destination[52..],
            value: Bias.Y);

        return true;
    }

    public bool TryValidateVertices(
        ReadOnlySpan<byte> meshlets,
        ReadOnlySpan<byte> stream,
        MeshVertexStream descriptor,
        int dispatchGroups)
    {
        if (dispatchGroups is < 1 or > 65535
            || !MeshletBuffer.TryGetGroupCount(
                data: meshlets,
                groups: out var groups)
            || groups != dispatchGroups)
        {
            return false;
        }

        for (var group = 0; group < groups; group++)
        {
            if (!MeshletBuffer.TryGetRange(
                    data: meshlets,
                    group: group,
                    range: out var range))
            {
                return false;
            }

            for (var lane = 0; lane < range.VertexCount; lane++)
            {
                var reference =
                    BinaryPrimitives.ReadUInt16LittleEndian(
                        source: meshlets[(range.VertexReferenceOffset + lane * sizeof(ushort))..]);

                if (!TryProject(
                        stream: stream,
                        descriptor: descriptor,
                        reference: reference,
                        position: out var _))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static void WriteRow(
        Span<byte> bytes,
        Vector3 row)
    {
        BinaryPrimitives.WriteSingleLittleEndian(
            destination: bytes,
            value: row.X);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: bytes[4..],
            value: row.Y);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: bytes[8..],
            value: row.Z);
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

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: 1);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[4..],
            value: 1);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[24..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[0x70..],
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[0x74..],
            value: 1);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: header[0x7C..],
            value: 4);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: element,
            value: 0.25f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: element[4..],
            value: 0.75f);

        if (!TryCreate(
                constants: constants,
                materials: materials,
                header: header,
                projection: out var projection)
            || projection.UvSelector != 1
            || !projection.TryProject(
                stream: element,
                descriptor: new MeshVertexStream(
                    HeaderOffset: 0x10,
                    Format: 2,
                    Stride: 8,
                    BaseOffset: 0,
                    ElementBytes: 8),
                reference: 0,
                position: out var point)
            || point
            != new Vector4(
                x: -0.5f,
                y: -0.5f,
                z: 0,
                w: 1)
            || projection.TryProject(
                stream: element[..7],
                descriptor: new MeshVertexStream(
                    HeaderOffset: 0x10,
                    Format: 2,
                    Stride: 8,
                    BaseOffset: 0,
                    ElementBytes: 8),
                reference: 0,
                position: out var _))
        {
            throw new InvalidOperationException(message: "Mesh stencil projection contract failed.");
        }

        Span<byte> hostConstants = stackalloc byte[HostConstantBytes];

        if (!projection.TryWriteHostConstants(
                descriptor: new MeshVertexStream(
                    HeaderOffset: 0x10,
                    Format: 2,
                    Stride: 8,
                    BaseOffset: 0,
                    ElementBytes: 8),
                groups: 92,
                destination: hostConstants)
            || BinaryPrimitives.ReadUInt32LittleEndian(source: hostConstants[12..]) != 92
            || ReadFloat(
                bytes: hostConstants,
                offset: 16)
            != 1
            || ReadFloat(
                bytes: hostConstants,
                offset: 36)
            != 1
            || projection.TryWriteHostConstants(
                descriptor: new MeshVertexStream(
                    HeaderOffset: 0x10,
                    Format: 2,
                    Stride: 8,
                    BaseOffset: 0,
                    ElementBytes: 8),
                groups: 65536,
                destination: hostConstants))
        {
            throw new InvalidOperationException(message: "Mesh stencil host constants contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[0x88..],
            value: float.NaN);

        if (TryCreate(
                constants: constants,
                materials: materials,
                header: header,
                projection: out var _,
                reason: out var failure)
            || failure == null)
        {
            throw new InvalidOperationException(message: "Mesh stencil projection accepted non-finite bias.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[0x88..],
            value: 0);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: materials[MaterialFlagsOffset..],
            value: 2);

        if (TryCreate(
                constants: constants,
                materials: materials,
                header: header,
                projection: out var _))
        {
            throw new InvalidOperationException(
                message: "Mesh stencil projection accepted an unimplemented material branch.");
        }
    }

    private static float ReadFloat(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(source: bytes[offset..]);
    }
}
