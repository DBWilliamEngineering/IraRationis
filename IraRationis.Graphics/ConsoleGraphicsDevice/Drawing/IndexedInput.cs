// /*
//  * @file IndexedInput.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\IndexedInput.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Drawing.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumIndexedUpload = 8 * 1024 * 1024;

    private static bool TryPlanIndexedUpload(
        RecordedBufferView vertex,
        RecordedBufferView index,
        uint count,
        uint first,
        int baseVertex,
        [NotNullWhen(returnValue: true)] out IndexedUploadPlan? plan)
    {
        plan = null;

        var indexSize = index.FormatOrStride switch
        {
            57U => 2UL,
            42U => 4UL,
            var _ => 0UL
        };

        if (indexSize == 0
            || count == 0
            || vertex.FormatOrStride is 0 or > 256
            || vertex.Size < vertex.FormatOrStride
            || vertex.Size > MaximumIndexedUpload
            || vertex.Address == 0
            || index.Address == 0
            || index.Address % indexSize != 0
            || vertex.Address > ulong.MaxValue - vertex.Size)
        {
            return false;
        }

        var start = first * indexSize;
        var bytes = count * indexSize;

        if (start > index.Size
            || bytes > index.Size - start
            || start > ulong.MaxValue - index.Address
            || bytes > ulong.MaxValue - (index.Address + start))
        {
            return false;
        }

        var offset = ((ulong)RectangleVertexOffset + vertex.Size + 3UL) & ~3UL;
        var capacity = offset + bytes;

        if (capacity > MaximumIndexedUpload)
        {
            return false;
        }

        plan = new IndexedUploadPlan(
            IndexAddress: index.Address + start,
            IndexFormat: index.FormatOrStride,
            VertexBytes: (int)vertex.Size,
            VertexStride: vertex.FormatOrStride,
            IndexOffset: (int)offset,
            IndexBytes: (int)bytes,
            Capacity: (int)capacity,
            BaseVertex: baseVertex);

        return true;
    }

    private static bool ValidateIndices(
        IndexedUploadPlan plan,
        ReadOnlySpan<byte> indices)
    {
        return TryGetVertexRange(
            plan: plan,
            indices: indices,
            byteOffset: out var _,
            byteCount: out var _);
    }

    // Preserve the original vertex-buffer origin and base-vertex arithmetic.
    // The range is relative to the original vertex view, not the selected indices.
    private static bool TryGetVertexRange(
        IndexedUploadPlan plan,
        ReadOnlySpan<byte> indices,
        out int byteOffset,
        out int byteCount)
    {
        byteOffset = 0;

        byteCount = 0;

        var size = plan.IndexFormat switch
        {
            57U => 2,
            42U => 4,
            var _ => 0
        };

        if (size == 0
            || plan.VertexStride == 0
            || plan.VertexBytes <= 0
            || indices.IsEmpty
            || indices.Length != plan.IndexBytes
            || indices.Length % size != 0)
        {
            return false;
        }

        var vertexCount = plan.VertexBytes / plan.VertexStride;
        var minimum = long.MaxValue;
        var maximum = -1L;

        for (var offset = 0; offset < indices.Length; offset += size)
        {
            var raw = size == 2
                ? BinaryPrimitives.ReadUInt16LittleEndian(source: indices[offset..])
                : BinaryPrimitives.ReadUInt32LittleEndian(source: indices[offset..]);

            var effective = raw + plan.BaseVertex;

            if (effective < 0 || effective >= vertexCount)
            {
                return false;
            }

            minimum = Math.Min(
                val1: minimum,
                val2: effective);

            maximum = Math.Max(
                val1: maximum,
                val2: effective);
        }

        byteOffset = checked((int)(minimum * plan.VertexStride));

        byteCount = checked((int)((maximum - minimum + 1) * plan.VertexStride));

        return byteCount > 0 && byteOffset <= plan.VertexBytes - byteCount;
    }

    private static void VerifyIndexedUpload()
    {
        var vertex = new RecordedBufferView { Address = 0x1000, Size = 96, FormatOrStride = 24 };
        var index = new RecordedBufferView { Address = 0x2000, Size = 16, FormatOrStride = 57 };

        if (!TryPlanIndexedUpload(
                vertex: vertex,
                index: index,
                count: 3,
                first: 2,
                baseVertex: -1,
                plan: out var plan)
            || plan.IndexAddress != 0x2004
            || plan.IndexBytes != 6
            || plan.IndexOffset != 352
            || !ValidateIndices(
                plan: plan,
                indices: [1, 0, 2, 0, 4, 0])
            || ValidateIndices(
                plan: plan,
                indices: [0, 0, 2, 0, 4, 0])
            || ValidateIndices(
                plan: plan,
                indices: [1, 0, 2, 0, 5, 0])
            || TryPlanIndexedUpload(
                vertex: vertex,
                index: index,
                count: 3,
                first: 7,
                baseVertex: 0,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "R20 16-bit indexed staging regression failed.");
        }

        index.FormatOrStride = 42;

        if (!TryPlanIndexedUpload(
                vertex: vertex,
                index: index,
                count: 3,
                first: 1,
                baseVertex: 0,
                plan: out var wide)
            || wide.IndexAddress != 0x2004
            || wide.IndexBytes != 12
            || !ValidateIndices(
                plan: wide,
                indices: [0, 0, 0, 0, 1, 0, 0, 0, 3, 0, 0, 0])
            || ValidateIndices(
                plan: wide,
                indices: [0, 0, 0, 0, 1, 0, 0, 0, 0xff, 0xff, 0xff, 0xff]))
        {
            throw new InvalidOperationException(message: "R20 32-bit indexed staging regression failed.");
        }

        var narrow = new IndexedUploadPlan(
            IndexAddress: 0x2000,
            IndexFormat: 57,
            VertexBytes: 1024,
            VertexStride: 16,
            IndexOffset: 1280,
            IndexBytes: 6,
            Capacity: 1286,
            BaseVertex: -1);

        if (!TryGetVertexRange(
                plan: narrow,
                indices: [3, 0, 5, 0, 4, 0],
                byteOffset: out var offset,
                byteCount: out var count)
            || offset != 32
            || count != 48
            || TryGetVertexRange(
                plan: narrow,
                indices: [0, 0, 5, 0, 4, 0],
                byteOffset: out var _,
                byteCount: out var _)
            || !TryGetVertexRange(
                plan: wide,
                indices: [1, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0],
                byteOffset: out offset,
                byteCount: out count)
            || offset != 24
            || count != 48)
        {
            throw new InvalidOperationException(message: "R26 referenced vertex range regression failed.");
        }

        Console.Error.WriteLine(
            value: "[graphics-probe] R20/R26 indexed staging bounds, range and base-vertex tests passed (CPU only).");
    }
}
