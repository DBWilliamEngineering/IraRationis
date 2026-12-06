// /*
//  * @file VersionedUploadProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\VersionedUploadProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // This diagnostic owns all input bytes. It does not infer writes through guest pointers.
    private static void VerifyVersionedUpload(
        nint device,
        nint queue,
        nint allocator,
        nint target,
        nint upload,
        nint readback,
        ReadOnlySpan<byte> initial)
    {
        var expected = initial.ToArray();
        var buffer = new VersionedUploadBuffer(length: expected.Length);

        buffer.Write(
            offset: 0,
            source: expected);

        var full = buffer.Capture()
            ?? throw new InvalidOperationException(message: "Initial upload was not scheduled.");

        ExecuteVersionedUpload(
            device: device,
            queue: queue,
            allocator: allocator,
            target: target,
            upload: upload,
            readback: readback,
            buffer: buffer,
            snapshot: full,
            expected: expected);

        if (buffer.Capture() is not null || buffer.CompletedVersion != full.Version)
        {
            throw new InvalidOperationException(message: "R51 initial completion or no-op detection failed.");
        }

        const int changeOffset = 128;
        const int changeLength = 64;

        var change = expected.AsSpan(
            start: changeOffset,
            length: changeLength);

        for (var index = 0; index < change.Length; index++)
        {
            change[index: index] ^= 0xFF;
        }

        buffer.Write(
            offset: changeOffset,
            source: change);

        var partial = buffer.Capture()
            ?? throw new InvalidOperationException(message: "Partial upload was not scheduled.");

        if (partial.Offset != changeOffset || partial.Bytes.Length != changeLength)
        {
            throw new InvalidOperationException(message: "R51 dirty range differs from the explicit write.");
        }

        ExecuteVersionedUpload(
            device: device,
            queue: queue,
            allocator: allocator,
            target: target,
            upload: upload,
            readback: readback,
            buffer: buffer,
            snapshot: partial,
            expected: expected);

        buffer.Write(
            offset: changeOffset,
            source: change);

        if (buffer.Capture() is not null || buffer.CompletedVersion != partial.Version)
        {
            throw new InvalidOperationException(message: "R51 unchanged write triggered a redundant upload.");
        }

        Console.WriteLine(
            value: $"[graphics-probe] IRX-R51: fullBytes={full.Bytes.Length}; partialBytes={partial.Bytes.Length}; "
            + $"uploads=2; unchangedUploads=0; completedVersion={buffer.CompletedVersion}; readback=verified.");
    }

    private static void ExecuteVersionedUpload(
        nint device,
        nint queue,
        nint allocator,
        nint target,
        nint upload,
        nint readback,
        VersionedUploadBuffer buffer,
        VersionedUploadBufferSnapshot snapshot,
        ReadOnlySpan<byte> expected)
    {
        var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
            value: upload,
            index: 8);

        var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
            value: upload,
            index: 9);

        var noRead = default(HostRange);
        var mapped = (void*)null;
        var list = nint.Zero;
        var submitted = false;
        var completed = false;

        try
        {
            CheckHostResult(
                resultCode: map(
                    upload,
                    0,
                    &noRead,
                    &mapped),
                operation: "R51 map upload");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "R51 upload map returned null.");
                }

                snapshot.Bytes.CopyTo(
                    destination: new Span<byte>(
                        pointer: mapped,
                        length: snapshot.Bytes.Length));
            }
            finally
            {
                var written = new HostRange { End = (nuint)snapshot.Bytes.Length };

                unmap(
                    upload,
                    0,
                    &written);
            }

            var listId = HostListId;

            var createList =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: 12);

            CheckHostResult(
                resultCode: createList(
                    device,
                    0,
                    0,
                    allocator,
                    0,
                    &listId,
                    &list),
                operation: "R51 create copy list");

            if (list == 0)
            {
                throw new InvalidOperationException(message: "R51 command list is null.");
            }

            var copy = (delegate* unmanaged[Stdcall]<nint, nint, ulong, nint, ulong, ulong, void>)Slot(
                value: list,
                index: 15);

            TransitionHostResource(
                list: list,
                resource: target,
                before: 0,
                after: CopyDestination);

            copy(
                list,
                target,
                (ulong)snapshot.Offset,
                upload,
                0,
                (ulong)snapshot.Bytes.Length);

            TransitionHostResource(
                list: list,
                resource: target,
                before: CopyDestination,
                after: CopySource);

            // Read back the whole destination to verify that untouched bytes remain intact.
            copy(
                list,
                readback,
                0,
                target,
                0,
                (ulong)expected.Length);

            TransitionHostResource(
                list: list,
                resource: target,
                before: CopySource,
                after: 0);

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)Slot(
                    value: list,
                    index: 9))(list),
                operation: "R51 close copy list");

            var execute = (delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
                value: queue,
                index: 10);

            buffer.MarkSubmitted(snapshot: snapshot);

            submitted = true;

            execute(
                queue,
                1,
                &list);

            WaitForHostCompletion(queue: queue);

            completed = true;

            buffer.CompleteAfterFenceWait(snapshot: snapshot);

            var read = new HostRange { End = (nuint)expected.Length };

            var mapReadback = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: readback,
                index: 8);

            var unmapReadback = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: 9);

            mapped = null;

            CheckHostResult(
                resultCode: mapReadback(
                    readback,
                    0,
                    &read,
                    &mapped),
                operation: "R51 map readback");

            try
            {
                if (mapped == null
                    || !new ReadOnlySpan<byte>(
                        pointer: mapped,
                        length: expected.Length).SequenceEqual(other: expected))
                {
                    throw new InvalidOperationException(message: "R51 versioned GPU buffer bytes differ.");
                }
            }
            finally
            {
                unmapReadback(
                    readback,
                    0,
                    &noRead);
            }
        }
        catch (Exception exception)
        {
            if (submitted && !completed)
            {
                Environment.FailFast(
                    message: "R51 cannot prove GPU completion; refusing unsafe resource release.",
                    exception: exception);
            }

            if (!submitted)
            {
                buffer.Cancel(snapshot: snapshot);
            }

            throw;
        }
        finally
        {
            if (list != 0)
            {
                _ = HostRelease(value: list);
            }
        }
    }
}
