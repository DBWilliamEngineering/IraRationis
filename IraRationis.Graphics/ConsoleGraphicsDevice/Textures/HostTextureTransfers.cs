// /*
//  * @file HostTextureTransfers.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\HostTextureTransfers.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const ulong MinimumTextureUploadCapacity = 64UL << 10;

    private const ulong MaximumBucketedTextureUploadBytes = 16UL << 20;

    private static readonly bool VersionedTextureUploadsEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_VERSIONED_TEXTURE_UPLOADS") == "1";
    private static readonly bool DirectLinearTextureUploadEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_DIRECT_LINEAR_TEXTURE_UPLOAD") != "0";

    private static UtilityContext AcquireTextureUploadContext(
        ulong requestedBytes,
        bool versioned = false)
    {
        var capacity = requestedBytes;

        if (!versioned && UtilityPoolingEnabled && requestedBytes is > 0 and <= MaximumBucketedTextureUploadBytes)
        {
            capacity = Math.Max(
                val1: MinimumTextureUploadCapacity,
                val2: BitOperations.RoundUpToPowerOf2(value: requestedBytes));
        }

        return AcquireUtilityContext(
            uploadBytes: capacity,
            descriptorCount: 0,
            versioned: versioned);
    }

    private static bool PrepareGuestTextureUpload(
        UtilityContext utility,
        HostTextureCopy plan,
        ResourceObject* resource,
        bool allowUnorderedAccess,
        out bool direct,
        out string failure,
        TextureUploadSelection? selection = null,
        ImmutableArray<Run> expectedBacking = default,
        bool allowRetiredPrivate = false)
    {
        direct = false;
        failure = string.Empty;
        var address = resource->Address;

        if (selection is null
            && DirectLinearTextureUploadEnabled
            && !utility.Versioned
            && !allowUnorderedAccess
            && TryGetDirectLinearUploadRange(
                plan: plan,
                sourceOffset: out var offset)
            && offset <= ulong.MaxValue - address
            && plan.Bytes <= utility.UploadBytes
            && plan.Bytes <= int.MaxValue)
        {
            var status = CaptureDirectLinearTextureUpload(
                utility: utility,
                plan: plan,
                address: address,
                offset: offset,
                expectedBacking: expectedBacking,
                failure: out failure,
                allowRetiredPrivate: allowRetiredPrivate);

            direct = status == MappedTextureSnapshotStatus.Captured;

            if (direct || status != MappedTextureSnapshotStatus.ReadFailed)
            {
                return direct;
            }
        }

        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: (int)plan.Layout.Size);

        try
        {
            var source = rented.AsSpan(
                start: 0,
                length: (int)plan.Layout.Size);

            if (allowUnorderedAccess)
            {
                if (!TryReadColorLutInputBacking(
                        resource: resource,
                        source: source))
                {
                    failure = "CPU LUT backing unavailable";

                    return false;
                }
            }
            else if (!TryReadGuestTextureSnapshot(
                         plan: plan,
                         address: address,
                         snapshot: rented,
                         selection: selection,
                         expectedBacking: expectedBacking,
                         allowRetiredPrivate: allowRetiredPrivate,
                         failure: out failure))
            {
                return false;
            }

            if (!PrepareHostTextureUpload(
                    utility: utility,
                    plan: plan,
                    source: source,
                    selection: selection))
            {
                failure = "host texture layout refused";

                return false;
            }

            failure = string.Empty;

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(array: rented);
        }
    }

    private static bool TryReadGuestTextureSnapshot(
        HostTextureCopy plan,
        ulong address,
        byte[] snapshot,
        TextureUploadSelection? selection,
        ImmutableArray<Run> expectedBacking,
        bool allowRetiredPrivate,
        out string failure)
    {
        if (selection is null)
        {
            var status = CaptureCpuTextureBytes(
                address: address,
                bytes: plan.Layout.Size,
                expected: expectedBacking,
                read: () => TryReadGuestMemory(
                    address: address,
                    destination: snapshot.AsSpan(
                        start: 0,
                        length: (int)plan.Layout.Size)),
                failure: out failure,
                allowRetiredPrivate: allowRetiredPrivate);

            if (status != MappedTextureSnapshotStatus.ReadFailed
                && (status != MappedTextureSnapshotStatus.MappingUnavailable || !expectedBacking.IsDefaultOrEmpty))
            {
                return status == MappedTextureSnapshotStatus.Captured;
            }
        }

        return TryGatherTexturePages(
            plan: plan,
            selection: selection,
            address: address,
            source: snapshot,
            pageSize: Environment.SystemPageSize,
            reader: TryReadGuestMemory,
            failure: out failure,
            verifyAuthority: true,
            expectedBacking: expectedBacking);
    }

    private static bool TryGetDirectLinearUploadRange(
        HostTextureCopy plan,
        out ulong sourceOffset)
    {
        sourceOffset = 0;

        if (plan.Layout.Planes is not [var plane]
            || plane.Mode != 0
            || plane.Mips is not [var mip]
            || plan.Pitches is not [var pitch]
            || plan.Offsets is not [0UL])
        {
            return false;
        }

        var rowBytes = (ulong)mip.Width * plane.Bytes;

        if (rowBytes != (ulong)mip.Pitch * plane.Bytes
            || rowBytes != pitch
            || plan.Bytes == 0
            || plan.Bytes != rowBytes * mip.Height
            || plane.Offset > plan.Layout.Size
            || mip.Offset > plan.Layout.Size - plane.Offset)
        {
            return false;
        }

        sourceOffset = plane.Offset + mip.Offset;

        return plan.Bytes <= plan.Layout.Size - sourceOffset;
    }

    private static MappedTextureSnapshotStatus CaptureDirectLinearTextureUpload(
        UtilityContext utility,
        HostTextureCopy plan,
        ulong address,
        ulong offset,
        ImmutableArray<Run> expectedBacking,
        out string failure,
        bool allowRetiredPrivate = false)
    {
        var staging = (ID3D12Resource*)utility.Upload;
        var noCpuReads = default(D3D12_RANGE);
        void* mapped = null;

        CheckHostResult(
            resultCode: staging->Map(
                Subresource: 0,
                pReadRange: &noCpuReads,
                ppData: &mapped),
            operation: "Map direct linear texture upload");

        var readAttempted = false;

        try
        {
            if (mapped == null)
            {
                failure = "direct upload staging map unavailable";

                return MappedTextureSnapshotStatus.ReadFailed;
            }

            var destination = (nint)mapped;

            bool ReadIntoUpload()
            {
                readAttempted = true;

                return TryReadGuestMemory(
                    address: address + offset,
                    destination: new Span<byte>(
                        pointer: (void*)destination,
                        length: (int)plan.Bytes));
            }

            return CaptureCpuTextureBytes(
                address: address,
                bytes: plan.Layout.Size,
                expected: expectedBacking,
                read: ReadIntoUpload,
                failure: out failure,
                allowRetiredPrivate: allowRetiredPrivate);
        }
        finally
        {
            var written = new D3D12_RANGE
            {
                End = readAttempted
                    ? (nuint)plan.Bytes
                    : 0
            };

            staging->Unmap(
                Subresource: 0,
                pWrittenRange: &written);
        }
    }

    private static bool PrepareHostTextureUpload(
        UtilityContext utility,
        HostTextureCopy plan,
        ReadOnlySpan<byte> source,
        TextureUploadSelection? selection = null)
    {
        if (plan.Bytes > utility.UploadBytes)
        {
            return false;
        }

        if (utility.Versioned)
        {
            var rented = ArrayPool<byte>.Shared.Rent(minimumLength: (int)plan.Bytes);

            try
            {
                var target = rented.AsSpan(
                    start: 0,
                    length: (int)plan.Bytes);

                target.Clear();

                if (!DetileTextureTexture(
                        plan: plan,
                        source: source,
                        destination: target,
                        selection: selection))
                {
                    return false;
                }

                // Compare an owned linear snapshot, not mutable guest memory or
                // a mapped write-combined heap. Still copy to the destination GPU
                // texture on every submission: upload reuse is not texture coherence.
                utility.PrepareVersionedUpload(data: target);

                return true;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(array: rented);
            }
        }

        var staging = utility.Upload;
        var noRead = default(HostRange);
        var written = default(HostRange);
        var mapped = (void*)null;

        var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
            value: staging,
            index: 8);

        var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
            value: staging,
            index: 9);

        CheckHostResult(
            resultCode: map(
                staging,
                0,
                &noRead,
                &mapped),
            operation: "Map host texture staging");

        try
        {
            if (mapped == null)
            {
                return false;
            }

            written.End = (nuint)plan.Bytes;

            // The copy footprint reads just the active texels or compressed blocks in each row.
            return DetileTextureTexture(
                plan: plan,
                source: source,
                destination: new Span<byte>(
                    pointer: mapped,
                    length: (int)plan.Bytes),
                selection: selection);
        }
        finally
        {
            unmap(
                staging,
                0,
                &written);
        }
    }

    private static bool TryHostTextureTransferRange(
        HostTextureTransferFootprint footprint,
        ulong bufferBytes,
        out uint rows,
        out uint rowBytes)
    {
        rows = 0;
        rowBytes = 0;

        if (footprint.Width is 0 or > 16384
            || footprint.Height is 0 or > 16384
            || footprint.RowPitch == 0
            || footprint.RowPitch % 256 != 0
            || footprint.Offset % 512 != 0
            || footprint.Offset > bufferBytes
            || !TextureUploadFormat(format: footprint.Format)
            || !TryCopyFormat(
                format: footprint.Format,
                element: out var element,
                block: out var block))
        {
            return false;
        }

        var widthBlocks = (footprint.Width + block - 1) / block;
        var heightBlocks = (footprint.Height + block - 1) / block;
        var activeBytes = widthBlocks * element;

        if (activeBytes == 0 || activeBytes > footprint.RowPitch)
        {
            return false;
        }

        // The final row needs only its active bytes, not trailing pitch padding.
        var required = (ulong)(heightBlocks - 1) * footprint.RowPitch + activeBytes;

        if (required > bufferBytes - footprint.Offset)
        {
            return false;
        }

        rows = heightBlocks;
        rowBytes = activeBytes;

        return true;
    }

    internal static void RecordHostTextureTransfer(
        nint list,
        nint texture,
        nint buffer,
        ulong bufferBytes,
        HostTextureTransferFootprint footprint,
        bool upload)
    {
        if (list == 0
            || texture == 0
            || buffer == 0
            || texture == buffer
            || !TryHostTextureTransferRange(
                footprint: footprint,
                bufferBytes: bufferBytes,
                rows: out var _,
                rowBytes: out var _))
        {
            throw new ArgumentException(
                message: "Invalid host texture transfer footprint.",
                paramName: nameof(footprint));
        }

        var image = new ClearProbeCopyLocation { Resource = texture, Offset = footprint.Subresource };

        var placed = new ClearProbeCopyLocation
        {
            Resource = buffer,
            Kind = 1,
            Offset = footprint.Offset,
            Format = footprint.Format,
            Width = footprint.Width,
            Height = footprint.Height,
            Depth = 1,
            Pitch = footprint.RowPitch
        };

        var copy =
            (delegate* unmanaged[Stdcall]<nint, ClearProbeCopyLocation*, uint, uint, uint, ClearProbeCopyLocation*,
                void*, void>)Slot(
                value: list,
                index: 16);

        if (upload)
        {
            copy(
                list,
                &image,
                0,
                0,
                0,
                &placed,
                null);
        }
        else
        {
            copy(
                list,
                &placed,
                0,
                0,
                0,
                &image,
                null);
        }
    }

    // Extend the existing native resource round-trip probe. Original RGBA8 data,
    // two unequal mip extents, nonzero placement, pitched rows and a real GPU copy.
    private static void VerifyHostTextureTransfers(
        nint queue,
        bool deferUpload = false,
        uint storageFormat = 28,
        uint copyFormat = 28)
    {
        const int bytes = 2048;

        HostTextureTransferFootprint[] footprints =
        [
            new(
                Subresource: 0,
                Format: copyFormat,
                Width: 7,
                Height: 5,
                RowPitch: 256,
                Offset: 0),
            new(
                Subresource: 1,
                Format: copyFormat,
                Width: 3,
                Height: 2,
                RowPitch: 256,
                Offset: 1536)
        ];

        var data = new byte[bytes];

        data
            .AsSpan()
            .Fill(value: 0xCD);

        foreach (var footprint in footprints)
        {
            if (!TryHostTextureTransferRange(
                    footprint: footprint,
                    bufferBytes: bytes,
                    rows: out var rows,
                    rowBytes: out var rowBytes))
            {
                throw new InvalidOperationException(message: "R57 valid footprint rejected.");
            }

            for (var row = 0U; row < rows; row++)
            {
                var offset = (int)(footprint.Offset + (ulong)row * footprint.RowPitch);

                for (var index = 0U; index < rowBytes; index++)
                {
                    data[offset + (int)index] = (byte)((footprint.Subresource * 43 + row * 19 + index * 7) & 255);
                }
            }
        }

        var first = footprints[0];

        if (TryHostTextureTransferRange(
                footprint: first with { RowPitch = 255 },
                bufferBytes: bytes,
                rows: out var _,
                rowBytes: out var _)
            || TryHostTextureTransferRange(
                footprint: first with { Offset = 1 },
                bufferBytes: bytes,
                rows: out var _,
                rowBytes: out var _)
            || TryHostTextureTransferRange(
                footprint: first,
                bufferBytes: 1024,
                rows: out var _,
                rowBytes: out var _)
            || TryHostTextureTransferRange(
                footprint: first with { Format = 0 },
                bufferBytes: bytes,
                rows: out var _,
                rowBytes: out var _))
        {
            throw new InvalidOperationException(message: "R57 invalid footprint accepted.");
        }

        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = 7,
            Height = 5,
            DepthOrArraySize = 1,
            MipLevels = 2,
            Format = storageFormat,
            SampleCount = 1
        };

        using var utility = AcquireUtilityContext(
            uploadBytes: bytes,
            descriptorCount: 0,
            versioned: true);

        utility.PrepareVersionedUpload(data: data);

        VerifyHostTextureRoundTrip(
            queue: queue,
            description: description,
            footprints: footprints,
            expected: data,
            utility: utility,
            deferUpload: deferUpload);

        if (!deferUpload && storageFormat == HostTextureViewFormats.Rgba8Unorm)
        {
            VerifyDirectLinearTextureUpload(queue: queue);
        }

        Console.WriteLine(
            value: storageFormat != 28
                ? $"[graphics-probe] R77 color storage readback passed: storage={storageFormat}; footprint={copyFormat}."
                : deferUpload
                    ? "[graphics-probe] R76 ordered texture upload and subsequent same-queue readback passed."
                    : "[graphics-probe] IRX-R57: mips=2; activeBytes=164; readback=verified; invalidFootprints=rejected.");
    }

    private static void VerifyTiledBc3Transfer(
        nint queue)
    {
        const uint linearFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM;
        const uint srgbFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_BC3_UNORM_SRGB;
        const uint typelessFormat = (uint)DXGI_FORMAT.DXGI_FORMAT_BC3_TYPELESS;
        const uint rowPitch = 128 * 16;
        const int bytes = (int)rowPitch * 117;

        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = 512,
            Height = 468,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = linearFormat,
            SampleCount = 1,
            Layout = 0x105,
            Flags = 0x300000
        };

        var typeless = description;
        typeless.Format = typelessFormat;

        if (!HostTextureViewFormats.IsSampledCompatible(
                guest: typeless,
                format: linearFormat)
            || !HostTextureViewFormats.IsSampledCompatible(
                guest: typeless,
                format: srgbFormat)
            || HostTextureViewFormats.IsSampledCompatible(
                guest: description,
                format: srgbFormat)
            || !HostTextureViewFormats.TryGetColorCopyFormat(
                storage: typelessFormat,
                format: out var copyFormat)
            || copyFormat != linearFormat)
        {
            throw new InvalidOperationException(message: "BC3 storage and typed view compatibility regressed.");
        }

        var footprint = new HostTextureTransferFootprint(
            Subresource: 0,
            Format: linearFormat,
            Width: 512,
            Height: 468,
            RowPitch: rowPitch,
            Offset: 0);

        var partialEdgeFootprint = footprint with { Width = 509, Height = 465 };

        if (!TryHostTextureTransferRange(
                footprint: partialEdgeFootprint,
                bufferBytes: bytes,
                rows: out var rows,
                rowBytes: out var rowBytes)
            || rows != 117
            || rowBytes != rowPitch
            || TryHostTextureTransferRange(
                footprint: partialEdgeFootprint,
                bufferBytes: bytes - 1,
                rows: out var _,
                rowBytes: out var _))
        {
            throw new InvalidOperationException(
                message: "BC3 transfer did not account for partially covered edge blocks.");
        }

        if (!SupportsHostTextureSampling(format: linearFormat))
        {
            Console.WriteLine(
                value: "[graphics-probe] BC3 footprint and view contracts passed (CPU only); GPU format unavailable.");

            return;
        }

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan == null
            || plan.Bytes != bytes
            || plan.Pitches.Length != 1
            || plan.Pitches[0] != rowPitch
            || plan.Offsets[0] != 0)
        {
            throw new InvalidOperationException(
                message: "Tiled BC3 texture upload footprint differs from the authored block extent.");
        }

        var linear = new byte[bytes];
        new Random(Seed: 0x105).NextBytes(buffer: linear);
        var tiled = new byte[checked((int)plan.Layout.Size)];

        WriteAuthoredTiledTexture(
            description: description,
            linear: linear,
            tiled: tiled,
            rowPitch: rowPitch);

        using var utility = AcquireTextureUploadContext(requestedBytes: bytes);

        if (!PrepareHostTextureUpload(
                utility: utility,
                plan: plan,
                source: tiled))
        {
            throw new InvalidOperationException(message: "Tiled BC3 texture upload preparation failed.");
        }

        description.Layout = 0;
        description.Flags = 0;

        VerifyHostTextureRoundTrip(
            queue: queue,
            description: description,
            footprints: [footprint],
            expected: linear,
            utility: utility,
            deferUpload: true);

        Console.WriteLine(
            value:
            $"[graphics-probe] Tiled BC3 blocks passed ordered GPU upload and readback (512x468, layout 0x105); transferBytes={bytes}; uploadCapacity={utility.UploadBytes}.");
    }

    private static void WriteAuthoredTiledTexture(
        ResourceDescription description,
        byte[] linear,
        byte[] tiled,
        uint rowPitch)
    {
        var create = (delegate* unmanaged[Stdcall]<ResourceDescription*, nint*, int>)TextureComputer.CreateAddress;
        nint computer = 0;

        CheckHostResult(
            resultCode: create(
                &description,
                &computer),
            operation: "authored texture computer creation");

        RequireHostObject(
            value: computer,
            name: "authored texture computer");

        try
        {
            var tile = (delegate* unmanaged[Stdcall]<nint, byte*, uint, uint, byte*, uint, uint, int>)Slot(
                value: computer,
                index: 8);

            fixed (byte* input = linear, output = tiled)
            {
                CheckHostResult(
                    resultCode: tile(
                        computer,
                        output,
                        0,
                        0,
                        input,
                        rowPitch,
                        0),
                    operation: "authored texture tiling");
            }
        }
        finally
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                value: computer,
                index: 1))(computer);
        }
    }

    private static void VerifyHostTextureRoundTrip(
        nint queue,
        ResourceDescription description,
        ReadOnlySpan<HostTextureTransferFootprint> footprints,
        ReadOnlySpan<byte> expected,
        UtilityContext utility,
        bool deferUpload)
    {
        var bytes = checked((ulong)expected.Length);
        nint texture = 0, readback = 0;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &texture),
                operation: "probe host texture");

            RequireHostObject(
                value: texture,
                name: "probe host texture");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "probe host texture readback");

            RequireHostObject(
                value: readback,
                name: "probe host texture readback");

            var list = utility.List;

            TransitionHostResource(
                list: list,
                resource: texture,
                before: 0,
                after: CopyDestination);

            foreach (var footprint in footprints)
            {
                RecordHostTextureTransfer(
                    list: list,
                    texture: texture,
                    buffer: utility.Upload,
                    bufferBytes: bytes,
                    footprint: footprint,
                    upload: true);
            }

            if (deferUpload)
            {
                TransitionHostResource(
                    list: list,
                    resource: texture,
                    before: CopyDestination,
                    after: 0);

                using var ordered = new OrderedTextureUploads(queue: queue);
                ordered.Submit(context: utility);

                using var consumer = AcquireUtilityContext(
                    uploadBytes: 0,
                    descriptorCount: 0);

                var consumerList = consumer.List;

                TransitionHostResource(
                    list: consumerList,
                    resource: texture,
                    before: 0,
                    after: CopySource);

                foreach (var footprint in footprints)
                {
                    RecordHostTextureTransfer(
                        list: consumerList,
                        texture: texture,
                        buffer: readback,
                        bufferBytes: bytes,
                        footprint: footprint,
                        upload: false);
                }

                TransitionHostResource(
                    list: consumerList,
                    resource: texture,
                    before: CopySource,
                    after: 0);

                consumer.SubmitAndWait(queue: queue);
                ordered.CompleteAfterFence();
            }
            else
            {
                TransitionHostResource(
                    list: list,
                    resource: texture,
                    before: CopyDestination,
                    after: CopySource);

                foreach (var footprint in footprints)
                {
                    RecordHostTextureTransfer(
                        list: list,
                        texture: texture,
                        buffer: readback,
                        bufferBytes: bytes,
                        footprint: footprint,
                        upload: false);
                }

                TransitionHostResource(
                    list: list,
                    resource: texture,
                    before: CopySource,
                    after: 0);

                utility.SubmitAndWait(queue: queue);
            }

            var read = new HostRange { End = (nuint)bytes };
            var noWrite = default(HostRange);
            var mapped = (void*)null;

            var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: readback,
                index: 8);

            var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: 9);

            CheckHostResult(
                resultCode: map(
                    readback,
                    0,
                    &read,
                    &mapped),
                operation: "probe texture readback map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "Probe texture readback mapping is null.");
                }

                var result = new ReadOnlySpan<byte>(
                    pointer: mapped,
                    length: expected.Length);

                foreach (var footprint in footprints)
                {
                    if (!TryHostTextureTransferRange(
                            footprint: footprint,
                            bufferBytes: bytes,
                            rows: out var rows,
                            rowBytes: out var rowBytes))
                    {
                        throw new InvalidOperationException(
                            message: "Probe texture transfer footprint became invalid.");
                    }

                    for (var row = 0U; row < rows; row++)
                    {
                        var offset = (int)(footprint.Offset + (ulong)row * footprint.RowPitch);
                        var count = (int)rowBytes;

                        if (!result
                                .Slice(
                                    start: offset,
                                    length: count)
                                .SequenceEqual(
                                    other: expected.Slice(
                                        start: offset,
                                        length: count)))
                        {
                            throw new InvalidOperationException(
                                message:
                                $"GPU texture readback differs at subresource {footprint.Subresource}, row {row}.");
                        }
                    }
                }
            }
            finally
            {
                unmap(
                    readback,
                    0,
                    &noWrite);
            }
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: texture);
        }
    }
}
