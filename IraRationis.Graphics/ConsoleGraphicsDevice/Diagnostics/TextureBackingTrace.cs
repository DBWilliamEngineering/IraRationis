// /*
//  * @file TextureBackingTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\TextureBackingTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file TextureBackingTrace.cs
 * @description Records bounded guest texture histories for unresolved GPU texture reads.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int TextureBackingHistoryCapacity = 16_384;

    private const int MaximumBackingEventsPerSource = 24;

    private const int MaximumTextureBackingStackFrames = 24;

    private const uint TraceWritableTextureFlags = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
        | D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL
        | D3D12_RESOURCE_FLAGS
            .D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

    private static readonly TextureBackingEvent[]? TextureBackingHistory =
        Environment.GetEnvironmentVariable(variable: "IRX_TEXTURE_BACKING_TRACE") == "1"
            ? new TextureBackingEvent[TextureBackingHistoryCapacity]
            : null;

    private static readonly Lock TextureBackingHistoryGate = new();

    private static long _textureBackingEvents;

    private static nuint _textureTraceImageBase;

    private static uint _textureTraceImageBytes;

    private static Func<ulong, ulong, ImmutableArray<MappedBackingRun>>? _captureTextureMappedBacking;

    private static Func<ulong, ulong, (ImmutableArray<MappedBackingRun> Runs, string Status)>?
        _describeTextureMappedBacking;
    private static Func<ulong, ulong, ulong, ulong,
        ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
        (ImmutableArray<MappedBackingRun> Runs, string Status) Destination)>? _describeTextureMappedBackingPair;

    [LibraryImport(
         libraryName: "ntdll.dll",
         EntryPoint = "RtlCaptureStackBackTrace"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial ushort CaptureTextureBackingStack(
        uint skip,
        uint count,
        nint* frames,
        uint* hash);

    public static void SetTextureBackingTraceImage(
        nuint imageBase,
        uint imageBytes,
        Func<ulong, ulong, ImmutableArray<MappedBackingRun>>? captureMappedBacking = null,
        Func<ulong, ulong, (ImmutableArray<MappedBackingRun> Runs, string Status)>? describeMappedBacking = null,
        Func<ulong, ulong, ulong, ulong, ((ImmutableArray<MappedBackingRun> Runs, string Status) Source,
            (ImmutableArray<MappedBackingRun> Runs, string Status) Destination)>? describeMappedBackingPair = null)
    {
        // Physical identity is a runtime dependency, independent of trace history.
        _captureTextureMappedBacking = captureMappedBacking;
        _describeTextureMappedBacking = describeMappedBacking;
        _describeTextureMappedBackingPair = describeMappedBackingPair;

        if (TextureBackingHistory is null)
        {
            return;
        }

        _textureTraceImageBase = imageBase;
        _textureTraceImageBytes = imageBytes;
    }

    private static void TraceTextureCreation(
        ResourceObject* resource)
    {
        if (TextureBackingHistory is null || !ShouldTraceTextureBacking(resource: resource))
        {
            return;
        }

        if (ResourceFootprint(
                description: resource->Description,
                info: out var footprint))
        {
            resource->TracedBackingSize = footprint.Size;
        }

        var creationCallSites = ReadTextureBackingGuestReturns();

        lock (TextureBackingHistoryGate)
        {
            AppendTextureBackingEvent(
                resource: resource,
                writerQueue: 0,
                operation: nameof(NewResource),
                guestCallSites: creationCallSites);
        }
    }

    private static TextureGuestCallSites ReadTextureBackingGuestReturns()
    {
        var imageBase = _textureTraceImageBase;
        var callSites = default(TextureGuestCallSites);

        if (imageBase == 0 || _textureTraceImageBytes == 0)
        {
            return callSites;
        }

        var frames = stackalloc nint[MaximumTextureBackingStackFrames];
        var lastError = Marshal.GetLastSystemError();

        var frameCount = CaptureTextureBackingStack(
            skip: 0,
            count: MaximumTextureBackingStackFrames,
            frames: frames,
            hash: null);

        Marshal.SetLastSystemError(error: lastError);

        var captured = 0;

        for (var index = 0; index < frameCount && captured < TextureGuestCallSites.Capacity; index++)
        {
            var address = (nuint)frames[index];

            if (address > imageBase && address - imageBase < _textureTraceImageBytes)
            {
                callSites[captured++] = (uint)(address - imageBase);
            }
        }

        return callSites;
    }

    private static string FormatTextureBackingGuestReturns(
        TextureGuestCallSites callSites)
    {
        if (callSites[0] == 0)
        {
            return "none";
        }

        var formatted = new StringBuilder();

        for (var index = 0; index < TextureGuestCallSites.Capacity && callSites[index] != 0; index++)
        {
            if (index != 0)
            {
                _ = formatted.Append(value: ',');
            }

            _ = formatted.Append(handler: $"0x{callSites[index]:X}");
        }

        return formatted.ToString();
    }

    private static void TraceTextureTargetBinding(
        ResourceObject* resource)
    {
        if (TextureBackingHistory is null
            || Volatile.Read(location: ref resource->TracedTargetBinding)
            || !ShouldTraceTextureBacking(resource: resource))
        {
            return;
        }

        lock (TextureBackingHistoryGate)
        {
            if (resource->TracedTargetBinding)
            {
                return;
            }

            Volatile.Write(
                location: ref resource->TracedTargetBinding,
                value: true);

            AppendTextureBackingEvent(
                resource: resource,
                writerQueue: 0,
                operation: nameof(RetainBoundTarget));
        }
    }

    private static bool ShouldTraceTextureBacking(
        ResourceObject* resource)
    {
        return resource->Description.Dimension is >= (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE1D
                and <= (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D
            && (resource->Description.Flags & TraceWritableTextureFlags) != 0
            && resource->Address != 0;
    }

    private static void TraceTextureBacking(
        ResourceObject* resource,
        [CallerMemberName] string operation = "")
    {
        if (TextureBackingHistory is null || !ShouldTraceTextureBacking(resource: resource))
        {
            return;
        }

        lock (TextureBackingHistoryGate)
        {
            AppendTextureBackingEvent(
                resource: resource,
                writerQueue: 0,
                operation: operation);
        }
    }

    private static void AppendTextureBackingEvent(
        ResourceObject* resource,
        nint writerQueue,
        string operation,
        TextureGuestCallSites guestCallSites = default,
        ulong? backingSize = null)
    {
        var slot = (int)(_textureBackingEvents % TextureBackingHistoryCapacity);
        var address = resource->Address;
        var size = backingSize ?? resource->TracedBackingSize;

        var mappedBacking = _captureTextureMappedBacking?.Invoke(
                arg1: address,
                arg2: size)
            ?? default(ImmutableArray<MappedBackingRun>);

        TextureBackingHistory![slot] = new TextureBackingEvent(
            Operation: operation,
            Address: address,
            Size: size,
            Generation: resource->Generation,
            Description: resource->Description,
            WriterQueue: writerQueue,
            Presents: Interlocked.Read(location: ref _presentSuccesses),
            GuestCallSites: guestCallSites,
            MappedBacking: mappedBacking);

        _textureBackingEvents++;
    }

    private static void ReportTextureBackingFailure(
        nint queue,
        PlanarColorTextureBinding[] textures)
    {
        var history = TextureBackingHistory;

        if (AllowIncompleteOperations)
        {
            var observations = Interlocked.Increment(location: ref _exploratoryTextureBackingReports);

            if (observations > 4 && (observations & (observations - 1)) != 0)
            {
                return;
            }
        }

        var consumerCallSites = FormatTextureBackingGuestReturns(callSites: ReadTextureBackingGuestReturns());

        var snapshot = Array.Empty<TextureBackingEvent>();
        var retained = 0;
        var total = 0L;

        if (history is not null)
        {
            lock (TextureBackingHistoryGate)
            {
                total = _textureBackingEvents;

                retained = (int)Math.Min(
                    val1: total,
                    val2: history.Length);

                snapshot = ArrayPool<TextureBackingEvent>.Shared.Rent(minimumLength: retained);
                var oldest = (int)((total - retained) % history.Length);

                var tail = Math.Min(
                    val1: retained,
                    val2: history.Length - oldest);

                history
                    .AsSpan(
                        start: oldest,
                        length: tail)
                    .CopyTo(destination: snapshot);

                history
                    .AsSpan(
                        start: 0,
                        length: retained - tail)
                    .CopyTo(destination: snapshot.AsSpan(start: tail));
            }
        }

        try
        {
            var firstRetained = total - retained;

            var events = snapshot.AsSpan(
                start: 0,
                length: retained);

            var report = new StringBuilder();

            _ = report.AppendLine(
                handler: $"[graphics] Texture backing history: consumerQueue=0x{queue:X}; "
                + $"enabled={history is not null}; events={total}; retained={retained}; "
                + $"oldestRetained={firstRetained + 1}; guestConsumerRvas={consumerCallSites}.");

            if (history is null)
            {
                _ = report.AppendLine(
                    value: "[graphics] Texture history disabled; live snapshot only. "
                    + "Set IRX_TEXTURE_BACKING_TRACE=1 for producer history.");
            }

            for (var slot = 0; slot < textures.Length; slot++)
            {
                var source = textures[slot].Source;

                if (!IsResource(value: source.Resource)
                    || ((ResourceObject*)source.Resource)->Generation != source.Generation)
                {
                    _ = report.AppendLine(
                        handler: $"[graphics] Texture backing input {slot} no longer has a live resource generation.");

                    continue;
                }

                var resource = (ResourceObject*)source.Resource;
                var description = resource->Description;

                var size = ResourceFootprint(
                    description: description,
                    info: out var footprint)
                    ? footprint.Size
                    : 0;

                (var mappedBacking, var mappingStatus) = _describeTextureMappedBacking?.Invoke(
                        arg1: resource->Address,
                        arg2: size)
                    ?? (_captureTextureMappedBacking?.Invoke(
                            arg1: resource->Address,
                            arg2: size)
                        ?? default(ImmutableArray<MappedBackingRun>),
                        "unspecified");

                var readiness = GetSampledTextureReadiness(
                    binding: textures[slot],
                    queue: queue);

                _ = report.AppendLine(
                    handler: $"[graphics] Texture backing input: slot={slot}; descriptor={source.Token}; "
                    + $"generation={resource->Generation}; address=0x{resource->Address:X}; "
                    + $"host=0x{resource->HostResource:X}; bytes={size}; readiness={readiness}; "
                    + $"format={description.Format}; flags=0x{description.Flags:X}; "
                    + $"writerQueue=0x{GetResourceWriterQueue(resource: source.Resource):X}; "
                    + $"mappingStatus={mappingStatus}; mappedBacking={FormatMappedBacking(backing: mappedBacking)}.");

                var memory = default(DescriptorMemoryInformation);
                var memoryInfoBytes = (nuint)sizeof(DescriptorMemoryInformation);

                if (resource->Address <= (ulong)nint.MaxValue
                    && QueryDescriptorMemory(
                        address: (nint)resource->Address,
                        information: &memory,
                        length: memoryInfoBytes)
                    == memoryInfoBytes)
                {
                    _ = report.AppendLine(
                        handler: $"[graphics] Texture backing memory: slot={slot}; "
                        + $"type=0x{memory.Type:X}; state=0x{memory.State:X}; protect=0x{memory.Protect:X}; "
                        + $"allocation=0x{memory.AllocationBase:X}; "
                        + $"region=0x{memory.BaseAddress:X}+0x{memory.RegionSize:X}.");
                }

                AppendTextureBackingMatches(
                    report: report,
                    history: events,
                    firstRetained: firstRetained,
                    generation: resource->Generation,
                    address: resource->Address,
                    size: size,
                    mappedBacking: mappedBacking);
            }

            Console.Error.Write(value: report.ToString());
        }
        finally
        {
            if (history is not null)
            {
                ArrayPool<TextureBackingEvent>.Shared.Return(
                    array: snapshot,
                    clearArray: true);
            }
        }
    }

    private static void AppendTextureBackingMatches(
        StringBuilder report,
        ReadOnlySpan<TextureBackingEvent> history,
        long firstRetained,
        long generation,
        ulong address,
        ulong size,
        ImmutableArray<MappedBackingRun> mappedBacking)
    {
        const int sameGeneration = 0;
        const int exactBacking = 1;
        const int overlap = 2;
        const int relationCount = 3;
        const int maximum = MaximumBackingEventsPerSource;
        Span<int> counts = stackalloc int[relationCount];

        Span<(int Index, bool VirtualOverlap, TextureBackingMatch PhysicalMatch)> matches =
            stackalloc (int, bool, TextureBackingMatch)[relationCount * maximum];

        counts.Clear();

        // O(history × physical comparison). Compare each retained candidate once, then format only the bounded results.
        for (var index = history.Length - 1; index >= 0; index--)
        {
            ref readonly var entry = ref history[index: index];
            var same = entry.Generation == generation;

            if ((same && counts[index: sameGeneration] == maximum)
                || (!same && counts[index: exactBacking] == maximum && counts[index: overlap] == maximum))
            {
                continue;
            }

            var virtualOverlap = OverlapsTextureBacking(
                address: address,
                size: size,
                entry: entry);

            var physicalMatch = CompareMappedBacking(
                current: mappedBacking,
                previous: entry.MappedBacking);

            var relation = (same, physicalMatch, virtualOverlap) switch
            {
                (true, var _, var _) => sameGeneration,
                (var _, TextureBackingMatch.Exact, var _) => exactBacking,
                (var _, TextureBackingMatch.Overlap, var _) or (var _, var _, true) => overlap,
                var _ => -1
            };

            if (relation >= 0 && counts[index: relation] < maximum)
            {
                matches[index: relation * maximum + counts[index: relation]++] = (index, virtualOverlap, physicalMatch);
            }
        }

        for (var pass = 0; pass < relationCount; pass++)
        {
            var relation = pass == sameGeneration
                ? "generation"
                : pass == exactBacking
                    ? "exact-backing"
                    : "overlap";

            foreach (var match in matches.Slice(
                         start: pass * maximum,
                         length: counts[index: pass]))
            {
                ref readonly var entry = ref history[index: match.Index];
                var description = entry.Description;
                var callSites = entry.GuestCallSites;

                _ = report.AppendLine(
                    handler:
                    $"[graphics] Texture backing event: relation={relation}; order={firstRetained + match.Index + 1}; presents={entry.Presents}; "
                    + $"operation={entry.Operation}; generation={entry.Generation}; address=0x{entry.Address:X}; bytes={entry.Size}; "
                    + $"extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
                    + $"format={description.Format}; flags=0x{description.Flags:X}; layout=0x{description.Layout:X}; "
                    + $"writerQueue=0x{entry.WriterQueue:X}; guestReturnRva=0x{callSites[0]:X}; "
                    + $"guestCallerRvas={FormatTextureBackingGuestReturns(callSites: callSites)}; "
                    + $"virtualOverlap={match.VirtualOverlap}; physicalMatch={match.PhysicalMatch}; "
                    + $"mappedBacking={FormatMappedBacking(backing: entry.MappedBacking)}.");
            }

            _ = report.AppendLine(
                handler: $"[graphics] Texture backing pass={pass}; matches={counts[index: pass]}; limit={maximum}.");
        }
    }

    private static bool OverlapsTextureBacking(
        ulong address,
        ulong size,
        TextureBackingEvent entry)
    {
        if (entry.Address >= address)
        {
            return entry.Address == address || entry.Address - address < size;
        }

        return address - entry.Address < entry.Size;
    }

    private static TextureBackingMatch CompareMappedBacking(
        ImmutableArray<MappedBackingRun> current,
        ImmutableArray<MappedBackingRun> previous)
    {
        return PhysicalBackingRanges.Compare(
            first: current,
            second: previous);
    }

    private static string FormatMappedBacking(
        ImmutableArray<MappedBackingRun> backing)
    {
        if (backing.IsDefaultOrEmpty)
        {
            return "unavailable";
        }

        var formatted = new StringBuilder();

        foreach (var run in backing)
        {
            if (formatted.Length != 0)
            {
                _ = formatted.Append(value: ',');
            }

            _ = formatted.Append(handler: $"{run.SectionId}:0x{run.ByteOffset:X}+0x{run.ByteLength:X}");
        }

        return formatted.ToString();
    }
}
