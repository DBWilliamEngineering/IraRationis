// /*
//  * @file RectangleUploadPages.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\RectangleUploadPages.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Drawing.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RectangleUploadAlignment = 256;

    private const int RectangleUploadPageBytes = 64 * 1024;

    private const int MaximumSharedRectangleUpload = RectangleUploadPageBytes / 4;

    private const int LargeRectangleUploadPageBytes = 4 * 1024 * 1024;

    private const int MinimumLargeRectangleUpload = 256 * 1024;

    private const int MaximumSharedLargeRectangleUpload = LargeRectangleUploadPageBytes / 2;

    private const int MaximumSmallUploadPadding = 4 * 1024;

    private const int MinimumRecycledSmallUpload = RectangleUploadPageBytes - MaximumSmallUploadPadding;

    private const int RecycledUploadAlignment = 64 * 1024;

    private static readonly bool UseRectangleUploadPages =
        Environment.GetEnvironmentVariable(variable: "IRX_RECTANGLE_UPLOAD_PAGES") != "0";
    private static readonly bool UseLargeRectangleUploadPages = UseRectangleUploadPages
        && Environment.GetEnvironmentVariable(
            variable: "IRX_RECTANGLE_UPLOAD_LARGE_PAGES")
        == "1";
    private static readonly RectangleUploadBufferPool? RectangleUploadPool =
        Environment.GetEnvironmentVariable(variable: "IRX_RECTANGLE_UPLOAD_RECYCLE") == "1"
            ? new RectangleUploadBufferPool(smallPageBytes: RectangleUploadPageBytes)
            : null;

    private static long _rectangleUploadSlices;

    private static long _rectangleUploadAllocations;

    private static long _rectangleUploadAllocatedBytes;

    private static long _largeRectangleUploadPages;

    private static long _largeRectangleUploadReuses;

    private static long _largeRectangleUploadFallbacks;

    private static long _recycledRectangleUploadBuffers;

    private static long _recycledRectangleUploadPages;

    private static bool TryReserveRectangleUpload(
        RecordedCommandState state,
        int bytes,
        out RecordedUploadSlice slice)
    {
        return TryReserveDrawUpload(
            state: state,
            bytes: bytes,
            allowSharedPage: true,
            slice: out slice);
    }

    private static bool TryReserveDrawUpload(
        RecordedCommandState state,
        int bytes,
        bool allowSharedPage,
        out RecordedUploadSlice slice)
    {
        slice = default(RecordedUploadSlice);

        var pageBytes = allowSharedPage
            ? GetRectangleUploadPageSize(
                bytes: bytes,
                smallPages: UseRectangleUploadPages,
                largePages: UseLargeRectangleUploadPages)
            : 0;

        var largePage = pageBytes == LargeRectangleUploadPageBytes;

        var currentPage = largePage
            ? state.LargeRectangleUploadPage
            : state.RectangleUploadPage;

        if (pageBytes != 0
            && currentPage is { } page
            && TryPlaceRectangleUpload(
                pageBytes: pageBytes,
                usedBytes: page.UsedBytes,
                bytes: bytes,
                start: out var offset))
        {
            slice = new RecordedUploadSlice(
                Host: page.Host,
                GpuAddress: page.GpuAddress + (uint)offset,
                Offset: offset);

            SetRectangleUploadPage(
                state: state,
                largePage: largePage,
                page: page with { UsedBytes = offset + bytes });

            state.RectangleUploadSliceCount++;
            Interlocked.Increment(location: ref _rectangleUploadSlices);

            if (largePage)
            {
                Interlocked.Increment(location: ref _largeRectangleUploadReuses);
            }

            return true;
        }

        if (bytes <= 0
            || state.UploadBytes > UploadBudget
            || (ulong)bytes > UploadBudget - state.UploadBytes
            || state.HostViews.Count >= MaximumCommandHostViews)
        {
            return false;
        }

        var remainingBudget = UploadBudget - state.UploadBytes;

        if ((ulong)pageBytes > remainingBudget)
        {
            pageBytes = 0;
        }

        var allocationBytes = pageBytes == 0
            ? bytes
            : pageBytes;

        _ = state.HostViews.EnsureCapacity(capacity: state.HostViews.Count + 1);

        var buffer = AcquireRectangleUploadBuffer(
            state: state,
            requestedBytes: allocationBytes,
            remainingBudget: remainingBudget,
            error: out var error);

        if (largePage && (pageBytes == 0 || buffer.Host == 0))
        {
            Interlocked.Increment(location: ref _largeRectangleUploadFallbacks);

            if (pageBytes != 0)
            {
                pageBytes = 0;

                buffer = AcquireRectangleUploadBuffer(
                    state: state,
                    requestedBytes: bytes,
                    remainingBudget: remainingBudget,
                    error: out error);
            }
        }

        if (buffer.Host == 0)
        {
            return allowSharedPage
                ? RejectRectangleDraw(reason: error ?? "host upload allocation failed")
                : RejectVertexFetchDraw(reason: error ?? "host upload allocation failed");
        }

        slice = new RecordedUploadSlice(
            Host: buffer.Host,
            GpuAddress: buffer.GpuAddress,
            Offset: 0);

        // One native reference per resource, retired with the command recording.
        state.HostViews.Add(item: buffer.Host);

        if (pageBytes != 0)
        {
            SetRectangleUploadPage(
                state: state,
                largePage: largePage,
                page: new RecordedUploadPage(
                    Host: buffer.Host,
                    GpuAddress: buffer.GpuAddress,
                    UsedBytes: bytes));

            if (largePage)
            {
                Interlocked.Increment(location: ref _largeRectangleUploadPages);
            }
        }

        state.UploadBytes += (ulong)buffer.Bytes;
        state.RectangleUploadSliceCount++;
        Interlocked.Increment(location: ref _rectangleUploadSlices);

        return true;
    }

    private static RectangleUploadBuffer AcquireRectangleUploadBuffer(
        RecordedCommandState state,
        int requestedBytes,
        ulong remainingBudget,
        out string? error)
    {
        error = null;
        var device = (nint)_host;
        var bytes = requestedBytes;
        Dictionary<nint, RectangleUploadBuffer>? recycledBuffers = null;
        RectangleUploadBuffer buffer = default;

        if (RectangleUploadPool is { } pool
            && TryGetRecycledUploadSize(
                bytes: requestedBytes,
                remainingBudget: remainingBudget,
                roundedBytes: out var roundedBytes))
        {
            bytes = roundedBytes;
            recycledBuffers = state.RectangleUploadBuffers ??= new Dictionary<nint, RectangleUploadBuffer>();
            _ = recycledBuffers.EnsureCapacity(capacity: recycledBuffers.Count + 1);

            if (pool.TryRent(
                    device: device,
                    bytes: bytes,
                    buffer: out buffer))
            {
                Interlocked.Increment(location: ref _recycledRectangleUploadBuffers);

                if (bytes == RectangleUploadPageBytes)
                {
                    Interlocked.Increment(location: ref _recycledRectangleUploadPages);
                }
            }
        }

        if (buffer.Host == 0)
        {
            var host = CreateRectangleUploadResource(
                bytes: bytes,
                gpuAddress: out var gpuAddress,
                error: out error);

            if (host == 0 && bytes != requestedBytes)
            {
                bytes = requestedBytes;
                recycledBuffers = null;

                host = CreateRectangleUploadResource(
                    bytes: bytes,
                    gpuAddress: out gpuAddress,
                    error: out error);
            }

            if (host == 0)
            {
                return default(RectangleUploadBuffer);
            }

            buffer = new RectangleUploadBuffer(
                Device: device,
                Host: host,
                GpuAddress: gpuAddress,
                Bytes: bytes);

            Interlocked.Increment(location: ref _rectangleUploadAllocations);

            Interlocked.Add(
                location1: ref _rectangleUploadAllocatedBytes,
                value: bytes);
        }

        recycledBuffers?.Add(
            key: buffer.Host,
            value: buffer);

        return buffer;
    }

    private static bool TryGetRecycledUploadSize(
        int bytes,
        ulong remainingBudget,
        out int roundedBytes)
    {
        roundedBytes = 0;

        var fitsSmallBucket = bytes is >= MinimumRecycledSmallUpload and <= RectangleUploadPageBytes;
        var fitsMultiPageBucket = bytes is > RectangleUploadPageBytes and <= LargeRectangleUploadPageBytes;

        if (!fitsSmallBucket && !fitsMultiPageBucket)
        {
            return false;
        }

        roundedBytes = (bytes + RecycledUploadAlignment - 1) & ~(RecycledUploadAlignment - 1);

        return (ulong)roundedBytes <= remainingBudget;
    }

    private static bool CanRecycleRectangleUploads(
        RecordedCommandState state,
        bool reset,
        int completedSlices)
    {
        // Each tracked draw slice completes after its segment fence, before the next segment's bindings.
        return reset
            && state.RectangleUploadBuffers is { Count: > 0 }
            && completedSlices == state.RectangleUploadSliceCount;
    }

    private static bool WasCompletedRectangleSlice(
        RectangleDrawBoundary rectangle)
    {
        return rectangle.Complete && Volatile.Read(location: ref rectangle.Upload.Phase) == 2;
    }

    private static bool WasCompletedVertexFetchSlice(
        VertexFetchDrawBoundary draw)
    {
        return draw.Complete
            && draw.Upload.TracksRecyclableSlice
            && Volatile.Read(location: ref draw.Upload.Phase) == VertexFetchUploadCompletedPhase;
    }

    private static nint CreateRectangleUploadResource(
        int bytes,
        out ulong gpuAddress,
        out string? error)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.AllocateRectangleUpload);
        gpuAddress = 0;
        error = null;
        nint native = 0;

        try
        {
            var resultCode = CreateHostResource(
                description: HostBufferDescription(bytes: (ulong)bytes),
                heapKind: 2,
                state: GenericRead,
                output: &native);

            if (resultCode < 0 || native == 0)
            {
                error = $"host upload allocation HRESULT=0x{resultCode:X8}";

                return 0;
            }

            gpuAddress = ((ID3D12Resource*)native)->GetGPUVirtualAddress();

            if (gpuAddress == 0
                || (gpuAddress & (RectangleUploadAlignment - 1)) != 0
                || (ulong)bytes > ulong.MaxValue - gpuAddress)
            {
                error = "host upload GPU address is invalid";

                return 0;
            }

            var resource = native;
            native = 0;

            return resource;
        }
        finally
        {
            if (native != 0)
            {
                _ = HostRelease(value: native);
            }
        }
    }

    private static int GetRectangleUploadPageSize(
        int bytes,
        bool smallPages,
        bool largePages)
    {
        if (smallPages && bytes is > 0 and <= MaximumSharedRectangleUpload)
        {
            return RectangleUploadPageBytes;
        }

        return largePages && bytes is >= MinimumLargeRectangleUpload and <= MaximumSharedLargeRectangleUpload
            ? LargeRectangleUploadPageBytes
            : 0;
    }

    private static void SetRectangleUploadPage(
        RecordedCommandState state,
        bool largePage,
        RecordedUploadPage page)
    {
        if (largePage)
        {
            state.LargeRectangleUploadPage = page;
        }
        else
        {
            state.RectangleUploadPage = page;
        }
    }

    private static bool TryPlaceRectangleUpload(
        int pageBytes,
        int usedBytes,
        int bytes,
        out int start)
    {
        start = 0;

        if (usedBytes < 0 || usedBytes > pageBytes || bytes <= 0)
        {
            return false;
        }

        start = (usedBytes + RectangleUploadAlignment - 1) & ~(RectangleUploadAlignment - 1);

        return bytes <= pageBytes - start;
    }

    private static void VerifyRectangleUploadPlacement()
    {
        if (!TryPlaceRectangleUpload(
                pageBytes: RectangleUploadPageBytes,
                usedBytes: 0,
                bytes: 263,
                start: out var first)
            || first != 0
            || !TryPlaceRectangleUpload(
                pageBytes: RectangleUploadPageBytes,
                usedBytes: first + 263,
                bytes: 327,
                start: out var next)
            || next != 512
            || !TryPlaceRectangleUpload(
                pageBytes: RectangleUploadPageBytes,
                usedBytes: RectangleUploadPageBytes - 256,
                bytes: 256,
                start: out var last)
            || last != RectangleUploadPageBytes - 256
            || TryPlaceRectangleUpload(
                pageBytes: RectangleUploadPageBytes,
                usedBytes: RectangleUploadPageBytes - 255,
                bytes: 1,
                start: out var _)
            || TryPlaceRectangleUpload(
                pageBytes: RectangleUploadPageBytes,
                usedBytes: int.MaxValue,
                bytes: 1,
                start: out var _))
        {
            throw new InvalidOperationException(
                message: "Rectangle upload page alignment, overlap, or capacity check failed.");
        }

        Console.WriteLine(value: "[graphics-probe] Rectangle upload page alignment and capacity passed (CPU only).");

        const int representativeUploadBytes = 852_992;
        const int largeUploadEnd = representativeUploadBytes * 4;

        if (GetRectangleUploadPageSize(
                bytes: representativeUploadBytes,
                smallPages: true,
                largePages: false)
            != 0
            || GetRectangleUploadPageSize(
                bytes: representativeUploadBytes,
                smallPages: true,
                largePages: true)
            != LargeRectangleUploadPageBytes
            || GetRectangleUploadPageSize(
                bytes: MinimumLargeRectangleUpload - 1,
                smallPages: true,
                largePages: true)
            != 0
            || GetRectangleUploadPageSize(
                bytes: MaximumSharedLargeRectangleUpload + 1,
                smallPages: true,
                largePages: true)
            != 0
            || !TryPlaceRectangleUpload(
                pageBytes: LargeRectangleUploadPageBytes,
                usedBytes: representativeUploadBytes,
                bytes: representativeUploadBytes,
                start: out var largeOffset)
            || largeOffset != representativeUploadBytes
            || !TryPlaceRectangleUpload(
                pageBytes: LargeRectangleUploadPageBytes,
                usedBytes: largeUploadEnd - representativeUploadBytes,
                bytes: representativeUploadBytes,
                start: out var fourthOffset)
            || fourthOffset + representativeUploadBytes != largeUploadEnd
            || TryPlaceRectangleUpload(
                pageBytes: LargeRectangleUploadPageBytes,
                usedBytes: largeUploadEnd,
                bytes: representativeUploadBytes,
                start: out var _))
        {
            throw new InvalidOperationException(
                message: "Large rectangle upload page classification or capacity check failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Large rectangle upload page classification and capacity passed (CPU only).");

        VerifyRectangleUploadRecycling();
    }

    private static void VerifyRectangleUploadRecycling()
    {
        const int requestedBytes = 852_993;
        const int allocationBytes = 917_504;

        if (!TryGetRecycledUploadSize(
                bytes: requestedBytes,
                remainingBudget: allocationBytes,
                roundedBytes: out var roundedBytes)
            || roundedBytes != allocationBytes
            || TryGetRecycledUploadSize(
                bytes: requestedBytes,
                remainingBudget: requestedBytes,
                roundedBytes: out var _)
            || !TryGetRecycledUploadSize(
                bytes: RectangleUploadPageBytes,
                remainingBudget: RectangleUploadPageBytes,
                roundedBytes: out var pageBytes)
            || pageBytes != RectangleUploadPageBytes
            || TryGetRecycledUploadSize(
                bytes: RectangleUploadPageBytes,
                remainingBudget: RectangleUploadPageBytes - 1,
                roundedBytes: out var _)
            || TryGetRecycledUploadSize(
                bytes: LargeRectangleUploadPageBytes + 1,
                remainingBudget: UploadBudget,
                roundedBytes: out var _))
        {
            throw new InvalidOperationException(
                message: "Rectangle upload recycling size class or budget check failed.");
        }

        const int recordedRectangleBytes = 65_004;

        if (!TryGetRecycledUploadSize(
                bytes: recordedRectangleBytes,
                remainingBudget: RectangleUploadPageBytes,
                roundedBytes: out var capacityBytes)
            || capacityBytes != RectangleUploadPageBytes
            || TryGetRecycledUploadSize(
                bytes: recordedRectangleBytes,
                remainingBudget: recordedRectangleBytes,
                roundedBytes: out var _)
            || TryGetRecycledUploadSize(
                bytes: MinimumRecycledSmallUpload - 1,
                remainingBudget: UploadBudget,
                roundedBytes: out var _)
            || GetRectangleUploadPageSize(
                bytes: recordedRectangleBytes,
                smallPages: true,
                largePages: true)
            != 0)
        {
            throw new InvalidOperationException(
                message: "Near-page rectangle capacity or dedicated upload checks failed.");
        }

        const int mediumRequestBytes = RectangleUploadPageBytes + 1;
        const int mediumCapacityBytes = RectangleUploadPageBytes * 2;
        const int maximumMediumRequestBytes = MinimumLargeRectangleUpload - 1;

        if (!TryGetRecycledUploadSize(
                bytes: mediumRequestBytes,
                remainingBudget: mediumCapacityBytes,
                roundedBytes: out var mediumCapacity)
            || mediumCapacity != mediumCapacityBytes
            || TryGetRecycledUploadSize(
                bytes: mediumRequestBytes,
                remainingBudget: mediumCapacityBytes - 1,
                roundedBytes: out var _)
            || !TryGetRecycledUploadSize(
                bytes: maximumMediumRequestBytes,
                remainingBudget: MinimumLargeRectangleUpload,
                roundedBytes: out var upperCapacity)
            || upperCapacity != MinimumLargeRectangleUpload
            || GetRectangleUploadPageSize(
                bytes: mediumRequestBytes,
                smallPages: true,
                largePages: true)
            != 0)
        {
            throw new InvalidOperationException(
                message: "Medium rectangle recycling capacity or dedicated upload checks failed.");
        }

        var buffer = new RectangleUploadBuffer(
            Device: 1,
            Host: 2,
            GpuAddress: 0x10000,
            Bytes: allocationBytes);

        var pool = new RectangleUploadBufferPool(smallPageBytes: RectangleUploadPageBytes);

        if (pool.TryRent(
                device: buffer.Device,
                bytes: allocationBytes,
                buffer: out var _)
            || !pool.TryReturn(buffer: buffer)
            || pool.TryRent(
                device: buffer.Device,
                bytes: allocationBytes - RecycledUploadAlignment,
                buffer: out var _)
            || !pool.TryRent(
                device: buffer.Device,
                bytes: allocationBytes,
                buffer: out var rented)
            || rented != buffer
            || pool.TryRent(
                device: buffer.Device,
                bytes: allocationBytes,
                buffer: out var _))
        {
            throw new InvalidOperationException(
                message: "Rectangle upload pool did not return an exclusive size-matched buffer.");
        }

        for (var index = 0; index < 8; index++)
        {
            var page = new RectangleUploadBuffer(
                Device: buffer.Device,
                Host: 100 + index,
                GpuAddress: 0x20000,
                Bytes: RectangleUploadPageBytes);

            if (!pool.TryReturn(buffer: page))
            {
                throw new InvalidOperationException(message: "Rectangle upload pool refused an eligible small page.");
            }
        }

        var excessPage = new RectangleUploadBuffer(
            Device: buffer.Device,
            Host: 108,
            GpuAddress: 0x20000,
            Bytes: RectangleUploadPageBytes);

        if (pool.TryReturn(buffer: excessPage)
            || !pool.TryReturn(buffer: buffer)
            || !pool.TryRent(
                device: buffer.Device,
                bytes: RectangleUploadPageBytes,
                buffer: out var _)
            || !pool.TryReturn(buffer: excessPage))
        {
            throw new InvalidOperationException(message: "Rectangle upload pool did not enforce its small-page limit.");
        }

        var state = new RecordedCommandState
        {
            RectangleUploadBuffers = new Dictionary<nint, RectangleUploadBuffer> { [key: buffer.Host] = buffer },
            RectangleUploadSliceCount = 1
        };

        var upload = new RectangleUpload(
            table: 0,
            vertex: 0,
            stride: 0,
            slice: default(RecordedUploadSlice));

        var boundary = new RectangleDrawBoundary(
            Upload: upload,
            Complete: true);

        if (WasCompletedRectangleSlice(rectangle: boundary))
        {
            throw new InvalidOperationException(message: "Unsubmitted rectangle allowed upload recycling.");
        }

        upload.Phase = 1;

        if (WasCompletedRectangleSlice(rectangle: boundary)
            || CanRecycleRectangleUploads(
                state: state,
                reset: true,
                completedSlices: 0))
        {
            throw new InvalidOperationException(message: "In-flight rectangle allowed upload recycling.");
        }

        upload.Phase = 2;

        if (!WasCompletedRectangleSlice(rectangle: boundary)
            || WasCompletedRectangleSlice(rectangle: boundary with { Complete = false })
            || CanRecycleRectangleUploads(
                state: state,
                reset: false,
                completedSlices: 1)
            || !CanRecycleRectangleUploads(
                state: state,
                reset: true,
                completedSlices: 1))
        {
            throw new InvalidOperationException(message: "Rectangle upload recycling retirement check failed.");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Rectangle upload recycling size, budget, and retirement checks passed (CPU only).");
    }
}
