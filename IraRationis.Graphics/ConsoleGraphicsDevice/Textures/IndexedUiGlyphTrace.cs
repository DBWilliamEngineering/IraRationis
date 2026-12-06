// /*
//  * @file IndexedUiGlyphTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\IndexedUiGlyphTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumGlyphAtlasBytes = 4 * 1024 * 1024;

    private const int MaximumGlyphCoverageReports = 12;

    private const int EarlyGlyphCoverageReports = MaximumGlyphCoverageReports / 2;

    private const int MinimumGlyphSamplePresentGap = 12;

    private const int MaximumGlyphsPerSample = 48;

    private const int MaximumGlyphExtent = 128;

    private static readonly Dictionary<IndexedUiVariant, (int Reports, long Present)> GlyphCoverageReports = new();

    private static readonly HashSet<(IndexedUiVariant Variant, int Quads)> GlyphCoverageShapes = new();

    private static void TraceIndexedUiGlyphCoverage(
        IndexedUiUpload upload,
        ReadOnlySpan<byte> indices,
        ReadOnlySpan<byte> vertices,
        int vertexOffset,
        ReadOnlySpan<byte> constants)
    {
        if (upload.Variant is not (IndexedUiVariant.AlphaMask or IndexedUiVariant.DualAlphaMask)
            || upload.Plan.VertexStride != 20
            || constants.Length < IndexedUiCompiler.VertexConstantBytes(variant: upload.Variant)
            || upload.Textures.Length == 0)
        {
            return;
        }

        var source = upload.Textures[0].Source;
        var resource = (ResourceObject*)source.Resource;
        var description = resource->Description;

        if (description.Format != HostTextureViewFormats.A8Unorm
            || description.DepthOrArraySize != 1
            || description.MipLevels != 1
            || (description.Flags & 7U) != 0
            || GetResourceWriterQueue(resource: source.Resource) != 0
            || !TryGetTextureView(
                source: source,
                viewFormat: out var viewFormat)
            || viewFormat != HostTextureViewFormats.A8Unorm
            || (source.Description is { } view
                && ReadDescriptorUInt32(
                    bytes: view,
                    offset: 8)
                != 5768)
            || !TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan is null
            || plan.Layout.Size is 0 or > MaximumGlyphAtlasBytes
            || plan.Layout.Planes[0] is not { Mode: 0, Bytes: 1, Mips: [var mip] } plane)
        {
            return;
        }

        var indexBytes = upload.Plan.IndexFormat == 57
            ? sizeof(ushort)
            : sizeof(uint);

        var quadBytes = 6 * indexBytes;

        if (indices.IsEmpty || indices.Length % quadBytes != 0)
        {
            return;
        }

        var quadCount = indices.Length / quadBytes;
        var present = Interlocked.Read(location: ref _presentSuccesses);

        lock (IndexedUiSourceTraceGate)
        {
            var previous = GlyphCoverageReports.GetValueOrDefault(key: upload.Variant);

            var earlyShape = previous.Reports < EarlyGlyphCoverageReports
                && !GlyphCoverageShapes.Contains(item: (upload.Variant, quadCount));

            if (previous.Reports >= MaximumGlyphCoverageReports
                || (!earlyShape && present - previous.Present < MinimumGlyphSamplePresentGap))
            {
                return;
            }

            GlyphCoverageShapes.Add(item: (upload.Variant, quadCount));
            GlyphCoverageReports[key: upload.Variant] = (previous.Reports + 1, present);
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: (int)plan.Layout.Size);

        try
        {
            var atlas = rented.AsSpan(
                start: 0,
                length: (int)plan.Layout.Size);

            if (!TryReadGuestMemory(
                    address: resource->Address,
                    destination: atlas))
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] Indexed UI glyph coverage: presents={present}; atlas={source.Token}; snapshot=unreadable.");

                return;
            }

            var sampleCount = Math.Min(
                val1: quadCount,
                val2: MaximumGlyphsPerSample);

            var examined = 0;
            var empty = 0;
            var transparent = 0;
            var offscreen = 0;
            var invalidBounds = 0;
            var firstEmpty = "none";
            var rows = MemoryMarshal.Cast<byte, Vector4>(span: constants);

            var positionRow = upload.Variant == IndexedUiVariant.DualAlphaMask
                ? 4
                : 2;

            for (var sample = 0; sample < sampleCount; sample++)
            {
                var quad = sampleCount == 1
                    ? 0
                    : sample * (quadCount - 1) / (sampleCount - 1);

                if (!TryGetGlyphBounds(
                        plan: upload.Plan,
                        indices: indices.Slice(
                            start: quad * quadBytes,
                            length: quadBytes),
                        indexBytes: indexBytes,
                        vertices: vertices,
                        vertexOffset: vertexOffset,
                        rows: rows,
                        positionRow: positionRow,
                        textureBounds: out var textureBounds,
                        clipCenter: out var clipCenter,
                        hasOpacity: out var hasOpacity))
                {
                    invalidBounds++;

                    continue;
                }

                if (clipCenter.X is < -1 or > 1 || clipCenter.Y is < -1 or > 1)
                {
                    offscreen++;

                    continue;
                }

                if (!hasOpacity)
                {
                    transparent++;

                    continue;
                }

                var left = Math.Max(
                    val1: 0,
                    val2: (int)(textureBounds.X * mip.Width) - 1);

                var top = Math.Max(
                    val1: 0,
                    val2: (int)(textureBounds.Y * mip.Height) - 1);

                var right = Math.Min(
                    val1: (int)mip.Width,
                    val2: (int)MathF.Ceiling(x: textureBounds.Z * mip.Width) + 1);

                var bottom = Math.Min(
                    val1: (int)mip.Height,
                    val2: (int)MathF.Ceiling(x: textureBounds.W * mip.Height) + 1);

                var width = right - left;

                if (width is <= 0 or > MaximumGlyphExtent || bottom - top is <= 0 or > MaximumGlyphExtent)
                {
                    invalidBounds++;

                    continue;
                }

                var start = plane.Offset + mip.Offset + (ulong)top * mip.Pitch + (uint)left;
                var end = start + (ulong)(bottom - top - 1) * mip.Pitch + (uint)width;

                if (end > (ulong)atlas.Length)
                {
                    invalidBounds++;

                    continue;
                }

                examined++;

                if (HasGlyphCoverage(
                        atlas: atlas,
                        start: start,
                        pitch: mip.Pitch,
                        width: width,
                        height: bottom - top))
                {
                    continue;
                }

                if (empty == 0)
                {
                    firstEmpty = FormattableString.Invariant(
                        formattable:
                        $"quad={quad},clip={clipCenter.X:F4}/{clipCenter.Y:F4},texels={left}/{top}/{width}/{bottom - top}");
                }

                empty++;
            }

            Console.Error.WriteLine(
                value:
                $"[graphics] Indexed UI glyph coverage: presents={present}; variant={upload.Variant}; atlas={source.Token}; "
                + $"quads={quadCount}; sampled={sampleCount}; examined={examined}; transparent={transparent}; "
                + $"offscreen={offscreen}; invalidBounds={invalidBounds}; empty={empty}; firstEmpty={firstEmpty}.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static bool HasGlyphCoverage(
        ReadOnlySpan<byte> atlas,
        ulong start,
        uint pitch,
        int width,
        int height)
    {
        for (var row = 0; row < height; row++)
        {
            var offset = (int)(start + (ulong)row * pitch);

            if (atlas
                    .Slice(
                        start: offset,
                        length: width)
                    .IndexOfAnyExcept(value: (byte)0)
                >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetGlyphBounds(
        IndexedUploadPlan plan,
        ReadOnlySpan<byte> indices,
        int indexBytes,
        ReadOnlySpan<byte> vertices,
        int vertexOffset,
        ReadOnlySpan<Vector4> rows,
        int positionRow,
        out Vector4 textureBounds,
        out Vector2 clipCenter,
        out bool hasOpacity)
    {
        textureBounds = default(Vector4);
        clipCenter = default(Vector2);
        hasOpacity = false;
        var minimum = Vector2.One;
        var maximum = Vector2.Zero;
        var positionMinimum = new Vector2(value: float.PositiveInfinity);
        var positionMaximum = new Vector2(value: float.NegativeInfinity);
        Span<uint> unique = stackalloc uint[4];
        var uniqueCount = 0;

        for (var indexOffset = 0; indexOffset < indices.Length; indexOffset += indexBytes)
        {
            var index = indexBytes == sizeof(ushort)
                ? BinaryPrimitives.ReadUInt16LittleEndian(source: indices[indexOffset..])
                : BinaryPrimitives.ReadUInt32LittleEndian(source: indices[indexOffset..]);

            if (unique[..uniqueCount]
                .Contains(value: index))
            {
                continue;
            }

            var offset = (index + plan.BaseVertex) * plan.VertexStride - vertexOffset;

            if (uniqueCount >= unique.Length || offset < 0 || offset > vertices.Length - 20)
            {
                return false;
            }

            unique[index: uniqueCount++] = index;

            var vertex = vertices.Slice(
                start: (int)offset,
                length: 20);

            var uv = MemoryMarshal.Read<Vector2>(source: vertex[4..]);
            var position = MemoryMarshal.Read<Vector2>(source: vertex[12..]);

            if (!float.IsFinite(f: uv.X)
                || !float.IsFinite(f: uv.Y)
                || uv.X is < 0 or > 1
                || uv.Y is < 0 or > 1
                || !float.IsFinite(f: position.X)
                || !float.IsFinite(f: position.Y))
            {
                return false;
            }

            hasOpacity |= MathF.FusedMultiplyAdd(
                    x: rows[index: 1].W,
                    y: vertex[index: 3] / 255.0f,
                    z: rows[index: 0].W)
                > 0;

            minimum = Vector2.Min(
                value1: minimum,
                value2: uv);

            maximum = Vector2.Max(
                value1: maximum,
                value2: uv);

            positionMinimum = Vector2.Min(
                value1: positionMinimum,
                value2: position);

            positionMaximum = Vector2.Max(
                value1: positionMaximum,
                value2: position);
        }

        if (uniqueCount != 4 || minimum.X >= maximum.X || minimum.Y >= maximum.Y)
        {
            return false;
        }

        var sourceCenter = (positionMinimum + positionMaximum) * 0.5f;

        clipCenter = new Vector2(
            x: TransformGlyphAxis(
                row: rows[index: positionRow],
                point: sourceCenter),
            y: TransformGlyphAxis(
                row: rows[index: positionRow + 1],
                point: sourceCenter));

        textureBounds = new Vector4(
            x: minimum.X,
            y: minimum.Y,
            z: maximum.X,
            w: maximum.Y);

        return float.IsFinite(f: clipCenter.X) && float.IsFinite(f: clipCenter.Y);
    }

    private static float TransformGlyphAxis(
        Vector4 row,
        Vector2 point)
    {
        return MathF.FusedMultiplyAdd(
            x: row.X,
            y: point.X,
            z: MathF.FusedMultiplyAdd(
                x: row.Y,
                y: point.Y,
                z: row.W));
    }
}
