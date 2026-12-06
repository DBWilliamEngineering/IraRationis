// /*
//  * @file DirectStorageModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\DirectStorageModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Memory;
using IraRationis.HLE.Memory.Models;
using IraRationis.HLE.Runtime.Models;
using IraRationis.HLE.Storage.BcPack;
using IraRationis.HLE.Storage.Models;
using Microsoft.Win32.SafeHandles;

namespace IraRationis.HLE.Storage;

public static unsafe class DirectStorageModule
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int NoInterface = unchecked((int)0x80004002);

    private const int NotImplemented = unchecked((int)0x80004001);

    private const int Pending = unchecked((int)0x8000000A);

    private const int InvalidData = unchecked((int)0x8007000D);

    private const int EndOfFile = unchecked((int)0x80070026);

    private const int Cancelled = unchecked((int)0x800704C7);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    private const ulong Zlib = 1;

    private const ulong BcPackModeMask = 0x1E;

    private const ulong BcPackBc1 = 2;

    private const ulong PageDestination = 1UL << 21;

    private const ulong MemorySource = 1UL << 22;

    private const ulong AutoSubmitDisabled = 1;

    private const long DefaultStagingBudgetBytes = 32L << 20;

    private const int InitialFailuresToLog = 4;

    private const string StrictLengthsVariable = "IRX_STORAGE_STRICT_LENGTH";

    private const string TraceVariable = "IRX_STORAGE_TRACE";

    private static readonly Guid FactoryId = new(g: "62959d11-d45f-4884-a0a3-f7862ea243ae");

    private static readonly nint FactoryTable = CreateFactoryTable();

    private static readonly nint FileTable = CreateFileTable();

    private static readonly nint StatusTable = CreateStatusTable();

    private static readonly nint QueueTable = CreateQueueTable();

    private static readonly nint Factory = NewObject(
        table: FactoryTable,
        state: new object());

    private static long _stagingBytes = DefaultStagingBudgetBytes;

    private static readonly object StagingGate = new();

    private static readonly long[] RequestFailures = new long[Enum.GetValues<StorageRequestFailure>()
        .Length];

    private static long _staged;

    internal static long NextStorageQueueId;

    internal static readonly bool StrictStorageLengths =
        Environment.GetEnvironmentVariable(variable: StrictLengthsVariable) != "0";

    internal static readonly bool EnableStorageTrace
        = Environment.GetEnvironmentVariable(variable: TraceVariable) == "1";

    public static HleModule Create()
    {
        return new HleModule(
            Name: "dstorage",
            Dlls: ["xcrdapi.dll"],
            Exports:
            [
                new HleExport(
                    Name: "DStorageGetFactory",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<Guid*, nint*, int>)&GetFactory)
            ]);
    }

    private static nint NewObject(
        nint table,
        object state)
    {
        var handle = GCHandle.Alloc(value: state);
        var instance = (StorageNativeObject*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(StorageNativeObject));

        instance->Table = table;

        instance->State = GCHandle.ToIntPtr(value: handle);

        instance->References = 1;

        return (nint)instance;
    }

    internal static T State<T>(
        nint self) where T : class
    {
        return (T)GCHandle.FromIntPtr(value: ((StorageNativeObject*)self)->State)
            .Target!;
    }

    private static uint Retain(
        nint self)
    {
        return self == Factory
            ? 1U
            : (uint)Interlocked.Increment(location: ref ((StorageNativeObject*)self)->References);
    }

    private static uint ReleaseCore(
        nint self)
    {
        if (self == Factory)
        {
            return 1;
        }

        var instance = (StorageNativeObject*)self;
        var remaining = Interlocked.Decrement(location: ref instance->References);

        if (remaining == 0)
        {
            var handle = GCHandle.FromIntPtr(value: instance->State);

            if (handle.Target is IDisposable disposable)
            {
                disposable.Dispose();
            }

            handle.Free();

            NativeMemory.Free(ptr: instance);
        }

        return (uint)remaining;
    }

    internal static void Drop(
        StorageCommand command)
    {
        if (command.File != 0)
        {
            ReleaseCore(self: command.File);
        }

        if (command.Status != 0)
        {
            ReleaseCore(self: command.Status);
        }
    }

    internal static void Discard(
        StorageCommand command)
    {
        if (command.Status != 0)
        {
            Volatile.Write(
                location: ref State<StorageStatusArray>(self: command.Status)
                    .Entries[command.Index],
                value: Cancelled);
        }

        Drop(command: command);
    }

    private static int Failure(
        Exception exception)
    {
        Console.Error.WriteLine(value: $"[dstorage] {exception.Message}");

        return exception switch
        {
            OutOfMemoryException => OutOfMemory,
            InvalidDataException => InvalidData,
            var _ => exception.HResult
        };
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetFactory(
        Guid* iid,
        nint* output)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        if (iid == null || *iid != FactoryId)
        {
            return NoInterface;
        }

        Console.WriteLine(value: "[dstorage] Factory created.");

        *output = Factory;

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(
        nint self)
    {
        return Retain(self: self);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(
        nint self)
    {
        return ReleaseCore(self: self);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(
        nint self,
        Guid* iid,
        nint* output)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        return NoInterface;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Missing(
        nint self)
    {
        Console.Error.WriteLine(value: "[dstorage] Unsupported interface method.");

        return NotImplemented;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int OpenFile(
        nint self,
        char* path,
        Guid* iid,
        nint* output)
    {
        if (path == null || output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        try
        {
            var original = new string(value: path);
            var translated = FileSystemModule.Translate(path: original) ?? original;

            var file = File.OpenHandle(
                path: translated,
                mode: FileMode.Open,
                access: FileAccess.Read,
                share: FileShare.Read,
                options: FileOptions.RandomAccess);

            try
            {
                *output = NewObject(
                    table: FileTable,
                    state: file);
            }
            catch
            {
                file.Dispose();

                throw;
            }

            Console.WriteLine(value: $"[dstorage] Opened {original}.");

            return 0;
        }
        catch (Exception exception)
        {
            return Failure(exception: exception);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateStatus(
        nint self,
        uint capacity,
        nint name,
        Guid* iid,
        nint* output)
    {
        if (output == null || capacity > int.MaxValue)
        {
            return InvalidArgument;
        }

        *output = 0;

        try
        {
            *output = NewObject(
                table: StatusTable,
                state: new StorageStatusArray(Entries: new int[capacity]));

            return 0;
        }
        catch (Exception exception)
        {
            return Failure(exception: exception);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateQueue(
        nint self,
        StorageQueueDescription* description,
        Guid* iid,
        nint* output)
    {
        if (description == null || output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        try
        {
            var autoSubmit = (description->Options & AutoSubmitDisabled) == 0;

            var queue = new DirectStorageQueue(
                capacity: description->Capacity,
                autoSubmit: autoSubmit);

            try
            {
                *output = NewObject(
                    table: QueueTable,
                    state: queue);
            }
            catch
            {
                queue.Dispose();

                throw;
            }

            Console.WriteLine(
                value: $"[dstorage] Queue created: capacity={description->Capacity}, priority={description->Priority}, "
                + $"options=0x{description->Options:X}, autoSubmit={autoSubmit} (serial worker).");

            return 0;
        }
        catch (Exception exception)
        {
            return Failure(exception: exception);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SetStaging(
        nint self,
        uint size)
    {
        lock (StagingGate)
        {
            _stagingBytes = size;

            Monitor.PulseAll(obj: StagingGate);
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetStatus(
        nint self,
        uint index)
    {
        return GetStatusCore(
            self: self,
            index: index);
    }

    private static int GetStatusCore(
        nint self,
        uint index)
    {
        var entries = State<StorageStatusArray>(self: self)
            .Entries;

        return index < entries.Length
            ? Volatile.Read(location: ref entries[index])
            : InvalidArgument;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static byte IsComplete(
        nint self,
        uint index)
    {
        return GetStatusCore(
                self: self,
                index: index)
            == Pending
                ? (byte)0
                : (byte)1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void EnqueueRequest(
        nint self,
        StorageRequest* request)
    {
        if (request == null)
        {
            return;
        }

        var supportedSource = (request->Options & ~(Zlib | BcPackModeMask | PageDestination | MemorySource)) == 0;

        var file = supportedSource && (request->Options & MemorySource) == 0
            ? request->Source
            : 0;

        if (file != 0)
        {
            Retain(self: file);
        }

        State<DirectStorageQueue>(self: self)
            .Enqueue(
                command: new StorageCommand(
                    Request: *request,
                    File: file,
                    Status: 0,
                    Index: 0));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void EnqueueStatus(
        nint self,
        nint status,
        uint index)
    {
        if (status == 0)
        {
            return;
        }

        var entries = State<StorageStatusArray>(self: status)
            .Entries;

        if (index >= entries.Length)
        {
            return;
        }

        Volatile.Write(
            location: ref entries[index],
            value: Pending);

        Retain(self: status);

        State<DirectStorageQueue>(self: self)
            .Enqueue(
                command: new StorageCommand(
                    Request: default(StorageRequest),
                    File: 0,
                    Status: status,
                    Index: index));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Submit(
        nint self)
    {
        State<DirectStorageQueue>(self: self)
            .Submit();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Close(
        nint self)
    {
        State<DirectStorageQueue>(self: self)
            .Dispose();
    }

    internal static int Execute(
        StorageRequest request,
        nint file,
        out int bytesWritten)
    {
        bytesWritten = 0;

        try
        {
            return ExecuteCore(
                request: request,
                file: file,
                bytesWritten: out bytesWritten);
        }
        catch (Exception exception)
        {
            return Failure(exception: exception);
        }
    }

    private static int RejectRequest(
        in StorageRequest request,
        int result,
        StorageRequestFailure failure,
        PhysicalPageWriteFailure pageFailure = PhysicalPageWriteFailure.None)
    {
        var count = Interlocked.Increment(location: ref RequestFailures[(int)failure]);

        if (EnableStorageTrace || count <= InitialFailuresToLog || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[dstorage] Request failed: 0x{result:X8}, options=0x{request.Options:X}, source={request.SourceSize}, "
                + $"destination={request.DestinationSize}, reason={failure}, pageFailure={pageFailure}, reasonCount={count}.");
        }

        return result;
    }

    private static int ExecuteCore(
        StorageRequest request,
        nint file,
        out int bytesWritten)
    {
        bytesWritten = 0;

        if ((request.Options & ~(Zlib | BcPackModeMask | PageDestination | MemorySource)) != 0)
        {
            return RejectRequest(
                request: request,
                result: NotImplemented,
                failure: StorageRequestFailure.UnsupportedOptions);
        }

        var bcPackMode = request.Options & BcPackModeMask;

        if (bcPackMode != 0
            && (BcPackExactTables.Configured
                ? BcPackExactTables.Instance is null || !BcPackExactDecoder.Supports(mode: bcPackMode)
                : bcPackMode != BcPackBc1 && !BcPackRgtcTables.HasTables(mode: bcPackMode)))
        {
            CaptureUnsupportedBcPack(
                request: request,
                file: file);

            return RejectRequest(
                request: request,
                result: NotImplemented,
                failure: StorageRequestFailure.UnsupportedBcPackMode);
        }

        if (request.Source == 0
            || request.Destination == 0
            || request.SourceSize > int.MaxValue
            || request.DestinationSize > int.MaxValue)
        {
            return RejectRequest(
                request: request,
                result: InvalidArgument,
                failure: StorageRequestFailure.InvalidRequest);
        }

        var inflate = (request.Options & Zlib) != 0;
        var bcPack = bcPackMode != 0;
        var blockBytes = BcPackExactDecoder.BlockBytes(mode: bcPackMode);
        var compressed = inflate || bcPack;
        var physical = (request.Options & PageDestination) != 0;
        var sourceSize = (int)request.SourceSize;
        var destinationSize = (int)request.DestinationSize;

        if ((!compressed
                && !DirectStoragePayload.IsRawLengthValid(
                    source: sourceSize,
                    destination: destinationSize,
                    strict: StrictStorageLengths))
            || (bcPack && (destinationSize == 0 || destinationSize % blockBytes != 0))
            || (bcPack
                && inflate
                && (request.IntermediateSize == 0 || request.IntermediateSize > request.DestinationSize)))
        {
            return RejectRequest(
                request: request,
                result: InvalidArgument,
                failure: StorageRequestFailure.InvalidLength);
        }

        // Normal raw reads go straight to the caller's destination.
        if (!compressed && !physical)
        {
            var result = Read(
                request: request,
                file: file,
                destination: new Span<byte>(
                    pointer: (void*)request.Destination,
                    length: sourceSize));

            if (result >= 0)
            {
                bytesWritten = sourceSize;
            }

            return result >= 0
                ? result
                : RejectRequest(
                    request: request,
                    result: result,
                    failure: StorageRequestFailure.ReadFailed);
        }

        // All compressed outputs are staged, including virtual zlib destinations. Reserve the
        // source, output and intermediate together so workers cannot deadlock acquiring a second lease.
        var staging = sourceSize
            + (compressed
                ? destinationSize
                : 0L)
            + (bcPack && inflate
                ? request.IntermediateSize
                : 0L);

        byte[]? sourceBuffer = null;
        byte[]? outputBuffer = null;

        AcquireStaging(bytes: staging);

        try
        {
            sourceBuffer = ArrayPool<byte>.Shared.Rent(minimumLength: sourceSize);

            var source = new ArraySegment<byte>(
                array: sourceBuffer,
                offset: 0,
                count: sourceSize);

            var result = Read(
                request: request,
                file: file,
                destination: source.AsSpan());

            if (result < 0)
            {
                return RejectRequest(
                    request: request,
                    result: result,
                    failure: StorageRequestFailure.ReadFailed);
            }

            if (!compressed)
            {
                result = PublishPhysicalPages(
                    request: request,
                    data: source.AsSpan());

                if (result < 0)
                {
                    return result;
                }

                bytesWritten = sourceSize;

                return 0;
            }

            outputBuffer = ArrayPool<byte>.Shared.Rent(minimumLength: destinationSize);

            var output = outputBuffer.AsSpan(
                start: 0,
                length: destinationSize);

            result = DecodePayload(
                request: request,
                source: source,
                output: output,
                inflate: inflate,
                bcPack: bcPack,
                bytesWritten: out var written);

            if (result < 0)
            {
                return result;
            }

            if (physical)
            {
                result = PublishPhysicalPages(
                    request: request,
                    data: output[..written]);

                if (result < 0)
                {
                    return result;
                }
            }
            else
            {
                output[..written]
                    .CopyTo(
                        destination: new Span<byte>(
                            pointer: (void*)request.Destination,
                            length: written));
            }

            bytesWritten = written;

            return 0;
        }
        finally
        {
            if (outputBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(array: outputBuffer);
            }

            if (sourceBuffer is not null)
            {
                ArrayPool<byte>.Shared.Return(array: sourceBuffer);
            }

            ReleaseStaging(bytes: staging);
        }
    }

    private static int DecodePayload(
        in StorageRequest request,
        ArraySegment<byte> source,
        Span<byte> output,
        bool inflate,
        bool bcPack,
        out int bytesWritten)
    {
        bytesWritten = 0;

        if (!bcPack)
        {
            return DirectStoragePayload.TryInflate(
                source: source,
                destination: output,
                strict: StrictStorageLengths,
                written: out bytesWritten)
                ? 0
                : RejectRequest(
                    request: request,
                    result: InvalidData,
                    failure: StorageRequestFailure.InvalidZlibPayload);
        }

        if (!inflate)
        {
            return DecodeBcPack(
                request: request,
                payload: source.AsSpan(),
                output: output,
                bytesWritten: out bytesWritten);
        }

        var intermediateSize = (int)request.IntermediateSize;
        var intermediate = ArrayPool<byte>.Shared.Rent(minimumLength: intermediateSize);

        try
        {
            var payload = intermediate.AsSpan(
                start: 0,
                length: intermediateSize);

            return DirectStoragePayload.TryInflate(
                source: source,
                destination: payload,
                strict: true,
                written: out var _)
                ? DecodeBcPack(
                    request: request,
                    payload: payload,
                    output: output,
                    bytesWritten: out bytesWritten)
                : RejectRequest(
                    request: request,
                    result: InvalidData,
                    failure: StorageRequestFailure.InvalidZlibPayload);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: intermediate);
        }
    }

    // Opt-in evidence only: unsupported memory-source requests remain untouched.
    // A successful file read does not change the original failure or publish data.
    private static void CaptureUnsupportedBcPack(
        StorageRequest request,
        nint file)
    {
        if (!BcPackFailureCapture.ShouldCapture(
                request: request,
                stage: "unsupported")
            || file == 0
            || (request.Options & MemorySource) != 0
            || request.Source == 0
            || request.Destination == 0
            || request.SourceSize == 0
            || request.SourceSize > BcPackFailureCapture.MaxSampleBytes)
        {
            return;
        }

        var length = (int)request.SourceSize;
        AcquireStaging(bytes: length);
        byte[]? buffer = null;

        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(minimumLength: length);

            var payload = buffer.AsSpan(
                start: 0,
                length: length);

            if (Read(
                    request: request,
                    file: file,
                    destination: payload)
                >= 0)
            {
                BcPackFailureCapture.Record(
                    request: request,
                    stage: "unsupported",
                    detail: "raw-source",
                    payload: payload);
            }
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or InvalidOperationException
                                              or OutOfMemoryException)
        {
            Console.Error.WriteLine(value: $"[dstorage] R24 capture read refused: {exception.GetType().Name}.");
        }
        finally
        {
            if (buffer != null)
            {
                ArrayPool<byte>.Shared.Return(array: buffer);
            }

            ReleaseStaging(bytes: length);
        }
    }

    private static int DecodeBcPack(
        in StorageRequest request,
        ReadOnlySpan<byte> payload,
        Span<byte> output,
        out int bytesWritten)
    {
        bytesWritten = 0;

        var mode = request.Options & BcPackModeMask;

        if (BcPackExactTables.Configured)
        {
            if (BcPackExactTables.Instance is not { } exactTables || !BcPackExactDecoder.Supports(mode: mode))
            {
                return RejectRequest(
                    request: request,
                    result: NotImplemented,
                    failure: StorageRequestFailure.UnsupportedBcPackMode);
            }

            if (!BcPackExactDecoder.TryDecode(
                    mode: mode,
                    compressed: payload,
                    destination: output,
                    tables: exactTables,
                    failure: out var exactFailure,
                    failedBlock: out var exactBlock))
            {
                BcPackFailureCapture.Record(
                    request: request,
                    stage: "exact-bcpack-rejected",
                    detail: $"{exactFailure}:block={exactBlock}",
                    payload: payload);

                return RejectRequest(
                    request: request,
                    result: InvalidData,
                    failure: StorageRequestFailure.BcPackDecodeRejected);
            }
        }
        else if (mode == BcPackBc1)
        {
            if (!BcPackBc1Decoder.TryDecode(
                    source: payload,
                    destination: output,
                    dictionary: BcPackDictionaryFile.Dictionary,
                    failure: out var failure,
                    failedBlock: out var block))
            {
                BcPackFailureCapture.Record(
                    request: request,
                    stage: "bc1-rejected",
                    detail: $"{failure}:block={block}",
                    payload: payload);

                return RejectRequest(
                    request: request,
                    result: InvalidData,
                    failure: StorageRequestFailure.BcPackDecodeRejected);
            }
        }
        else if (!BcPackRgtcTables.TryGet(
                     mode: mode,
                     tables: out var tables)
                 || tables is null
                 || !BcPackRgtcDecoder.TryDecode(
                     mode: mode,
                     source: payload,
                     destination: output,
                     tables: tables))
        {
            BcPackFailureCapture.Record(
                request: request,
                stage: "rgtc-rejected",
                detail: "stream-or-table",
                payload: payload);

            return RejectRequest(
                request: request,
                result: InvalidData,
                failure: StorageRequestFailure.BcPackDecodeRejected);
        }

        bytesWritten = output.Length;

        return 0;
    }

    private static int PublishPhysicalPages(
        in StorageRequest request,
        ReadOnlySpan<byte> data)
    {
        return PhysicalPageModule.WritePhysical(
            pages: (nuint*)request.Destination,
            offset: request.DestinationPageOffset,
            data: data,
            failure: out var failure)
            ? 0
            : RejectRequest(
                request: request,
                result: InvalidArgument,
                failure: StorageRequestFailure.PhysicalPagePublication,
                pageFailure: failure);
    }

    private static int Read(
        StorageRequest request,
        nint file,
        Span<byte> destination)
    {
        if ((request.Options & MemorySource) != 0)
        {
            new ReadOnlySpan<byte>(
                pointer: (void*)request.Source,
                length: destination.Length).CopyTo(destination: destination);

            return 0;
        }

        if (file == 0 || request.Offset > long.MaxValue - (ulong)destination.Length)
        {
            return InvalidArgument;
        }

        var handle = State<SafeFileHandle>(self: file);
        var done = 0;

        while (done < destination.Length)
        {
            var read = RandomAccess.Read(
                handle: handle,
                buffer: destination[done..],
                fileOffset: (long)request.Offset + done);

            if (read == 0)
            {
                return EndOfFile;
            }

            done += read;
        }

        return 0;
    }

    private static void AcquireStaging(
        long bytes)
    {
        if (bytes == 0)
        {
            return;
        }

        lock (StagingGate)
        {
            while (_staged != 0 && _staged + bytes > _stagingBytes)
            {
                Monitor.Wait(obj: StagingGate);
            }

            _staged += bytes;
        }
    }

    private static void ReleaseStaging(
        long bytes)
    {
        if (bytes == 0)
        {
            return;
        }

        lock (StagingGate)
        {
            _staged -= bytes;

            Monitor.PulseAll(obj: StagingGate);
        }
    }

    private static nint* NewTable(
        int slots)
    {
        var table = (nint*)NativeMemory.Alloc(
            elementCount: (nuint)slots,
            elementSize: (nuint)sizeof(nint));

        for (var index = 0; index < slots; index++)
        {
            table[index] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Missing;
        }

        table[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&Query;

        table[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;

        table[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release;

        return table;
    }

    private static nint CreateFactoryTable()
    {
        var table = NewTable(slots: 16);

        table[4] = (nint)(delegate* unmanaged[Stdcall]<nint, char*, Guid*, nint*, int>)&OpenFile;

        table[5] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint, Guid*, nint*, int>)&CreateStatus;

        table[8] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&SetStaging;

        table[10] = (nint)(delegate* unmanaged[Stdcall]<nint, StorageQueueDescription*, Guid*, nint*, int>)&CreateQueue;

        return (nint)table;
    }

    private static nint CreateFileTable()
    {
        return (nint)NewTable(slots: 8);
    }

    private static nint CreateStatusTable()
    {
        var table = NewTable(slots: 5);

        table[3] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, byte>)&IsComplete;

        table[4] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&GetStatus;

        return (nint)table;
    }

    private static nint CreateQueueTable()
    {
        var table = NewTable(slots: 12);

        table[3] = (nint)(delegate* unmanaged[Stdcall]<nint, StorageRequest*, void>)&EnqueueRequest;

        table[4] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, void>)&EnqueueStatus;

        table[6] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&Submit;

        table[8] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&Close;

        return (nint)table;
    }
}
