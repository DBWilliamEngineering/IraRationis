// /*
//  * @file IndexedColorUpload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\IndexedColorUpload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Buffers.Binary;
using IraRationis.Graphics.Diagnostics;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumCompactIndexBytes = 8 * 1024;

    private const int MaximumCompactVertexBytes = 64 * 1024;

    private static readonly bool EnableCompactIndexedUpload =
        Environment.GetEnvironmentVariable(variable: "IRX_COMPACT_INDEX_UPLOAD") != "0";

    private static int _compactIndexedColorUploads;

    private static bool TryPrepareCompactIndexedColorUpload(
        RectangleUpload upload,
        IndexedUploadPlan plan)
    {
        if (plan.IndexBytes is <= 0 or > MaximumCompactIndexBytes)
        {
            return false;
        }

        Span<byte> indices = stackalloc byte[plan.IndexBytes];

        if (!TryReadGuestMemory(
                address: plan.IndexAddress,
                destination: indices))
        {
            Environment.FailFast(message: "[graphics] Indexed color compact staging could not read the guest indices.");
        }

        if (!TryGetVertexRange(
                plan: plan,
                indices: indices,
                byteOffset: out var vertexOffset,
                byteCount: out var vertexBytes))
        {
            Environment.FailFast(
                message: "[graphics] Indexed color compact staging found an index outside the guest vertex view.");
        }

        if (vertexBytes > MaximumCompactVertexBytes || vertexBytes >= plan.VertexBytes)
        {
            return false;
        }

        var stagingBytes = vertexBytes + upload.ConstantBytes;

        var rented = stagingBytes > RectangleStackSnapshotLimit
            ? ArrayPool<byte>.Shared.Rent(minimumLength: stagingBytes)
            : null;

        try
        {
            var staging = rented == null
                ? stackalloc byte[stagingBytes]
                : rented.AsSpan(
                    start: 0,
                    length: stagingBytes);

            var vertices = staging[..vertexBytes];
            var constants = staging[vertexBytes..];
            Span<byte> token = stackalloc byte[16];
            Span<byte> recheck = stackalloc byte[16];

            if (!TryReadGuestMemory(
                    address: upload.Table,
                    destination: token)
                || BinaryPrimitives.ReadUInt32LittleEndian(source: token) != ConstantTag
                || !TryReadGuestMemory(
                    address: upload.Vertex + (ulong)vertexOffset,
                    destination: vertices))
            {
                Environment.FailFast(
                    message:
                    "[graphics] Indexed color compact staging could not read the guest descriptor or vertices.");
            }

            var requiredBytes = upload.ConstantBytes;

            if (upload.IndexedArray
                && !TryConstantExtent(
                    plan: plan,
                    vertices: vertices,
                    indices: indices,
                    bytes: out requiredBytes,
                    vertexOffset: vertexOffset))
            {
                Environment.FailFast(
                    message: "[graphics] Indexed color compact staging could not determine the constant extent.");
            }

            var address = BinaryPrimitives.ReadUInt64LittleEndian(source: token[8..]);
            var declaredBytes = BinaryPrimitives.ReadUInt32LittleEndian(source: token[4..]);

            if (address == 0
                || requiredBytes > constants.Length
                || declaredBytes < (uint)requiredBytes
                || address > ulong.MaxValue - (ulong)requiredBytes
                || !TryReadGuestMemory(
                    address: address,
                    destination: constants[..requiredBytes])
                || !TryReadGuestMemory(
                    address: upload.Table,
                    destination: recheck)
                || !token.SequenceEqual(other: recheck))
            {
                Environment.FailFast(
                    message: "[graphics] Indexed color compact staging found unreadable or changed constants.");
            }

            constants[requiredBytes..]
                .Clear();

            WriteCompactIndexedUpload(
                host: upload.Slice.Host,
                hostOffset: upload.Slice.Offset,
                capacity: upload.Capacity,
                constantDestination: upload.ConstantOffset,
                vertexDestination: RectangleVertexOffset + vertexOffset,
                indexDestination: plan.IndexOffset,
                constants: constants,
                vertices: vertices,
                indices: indices);
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(
                    array: rented,
                    clearArray: true);
            }
        }

        var count = Interlocked.Increment(location: ref _compactIndexedColorUploads);

        if (GraphicsLogSampling.IsSample(count: count))
        {
            Console.Error.WriteLine(
                value: $"[performance] Indexed color compact upload: observations={count}; "
                + $"vertexOffset={vertexOffset}; vertexBytes={vertexBytes}; indexBytes={plan.IndexBytes}; "
                + $"constantBytes={upload.ConstantBytes}; copiedBytes={stagingBytes + plan.IndexBytes}; allocationBytes={upload.Capacity}.");
        }

        return true;
    }

    private static void WriteCompactIndexedUpload(
        nint host,
        int hostOffset,
        int capacity,
        int constantDestination,
        int vertexDestination,
        int indexDestination,
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> vertices,
        ReadOnlySpan<byte> indices)
    {
        var noRead = default(HostRange);
        var mapped = (void*)null;

        var result = ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
            value: host,
            index: 8))(
            host,
            0,
            &noRead,
            &mapped);

        if (result < 0 || mapped == null)
        {
            Environment.FailFast(message: $"[graphics] Compact indexed upload Map HRESULT=0x{result:X8}.");
        }

        var written = default(HostRange);

        try
        {
            // Retain the original input-assembler addresses and base vertex.
            var destination = new Span<byte>(
                pointer: (byte*)mapped + hostOffset,
                length: capacity);

            vertices.CopyTo(
                destination: destination.Slice(
                    start: vertexDestination,
                    length: vertices.Length));

            indices.CopyTo(
                destination: destination.Slice(
                    start: indexDestination,
                    length: indices.Length));

            constants.CopyTo(
                destination: destination.Slice(
                    start: constantDestination,
                    length: constants.Length));

            written.Begin =
                (nuint)(hostOffset
                    + Math.Min(
                        val1: constantDestination,
                        val2: Math.Min(
                            val1: vertexDestination,
                            val2: indexDestination)));

            written.End = (nuint)(hostOffset
                + Math.Max(
                    val1: constantDestination + constants.Length,
                    val2: Math.Max(
                        val1: vertexDestination + vertices.Length,
                        val2: indexDestination + indices.Length)));
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: host,
                index: 9))(
                host,
                0,
                &written);
        }
    }
}
