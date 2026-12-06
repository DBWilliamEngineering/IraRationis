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
    private const uint TraceWritableTextureFlags = (uint)(D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET |
                                                          D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL |
                                                          D3D12_RESOURCE_FLAGS
                                                              .D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

    private static readonly TextureBackingEvent[]? TextureBackingHistory =
        Environment.GetEnvironmentVariable("IRX_TEXTURE_BACKING_TRACE") == "1"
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

    [LibraryImport("ntdll.dll", EntryPoint = "RtlCaptureStackBackTrace")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial ushort CaptureTextureBackingStack(uint skip, uint count, nint* frames, uint* hash);

    public static void SetTextureBackingTraceImage(nuint imageBase, uint imageBytes,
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

    private static void TraceTextureCreation(ResourceObject* resource)
    {
        if (TextureBackingHistory is null || !ShouldTraceTextureBacking(resource))
        {
            return;
        }

        if (ResourceFootprint(resource->Description, out var footprint))
        {
            resource->TracedBackingSize = footprint.Size;
        }

        var creationCallSites = ReadTextureBackingGuestReturns();

        lock (TextureBackingHistoryGate)
        {
            AppendTextureBackingEvent(resource, 0, nameof(NewResource), creationCallSites);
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
        var frameCount = CaptureTextureBackingStack(0, MaximumTextureBackingStackFrames, frames, null);
        Marshal.SetLastSystemError(lastError);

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

    private static string FormatTextureBackingGuestReturns(TextureGuestCallSites callSites)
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
                _ = formatted.Append(',');
            }

            _ = formatted.Append($"0x{callSites[index]:X}");
        }

        return formatted.ToString();
    }

    private static void TraceTextureTargetBinding(ResourceObject* resource)
    {
        if (TextureBackingHistory is null || Volatile.Read(ref resource->TracedTargetBinding) ||
            !ShouldTraceTextureBacking(resource))
        {
            return;
        }

        lock (TextureBackingHistoryGate)
        {
            if (resource->TracedTargetBinding)
            {
                return;
            }

            Volatile.Write(ref resource->TracedTargetBinding, true);

            AppendTextureBackingEvent(resource, 0, nameof(RetainBoundTarget));
        }
    }

    private static bool ShouldTraceTextureBacking(ResourceObject* resource)
    {
        return resource->Description.Dimension is >= (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE1D
                   and <= (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D &&
               (resource->Description.Flags & TraceWritableTextureFlags) != 0 && resource->Address != 0;
    }

    private static void TraceTextureBacking(ResourceObject* resource, [CallerMemberName] string operation = "")
    {
        if (TextureBackingHistory is null || !ShouldTraceTextureBacking(resource))
        {
            return;
        }

        lock (TextureBackingHistoryGate)
        {
            AppendTextureBackingEvent(resource, 0, operation);
        }
    }

    private static void AppendTextureBackingEvent(ResourceObject* resource, nint writerQueue, string operation,
        TextureGuestCallSites guestCallSites = default, ulong? backingSize = null)
    {
        var slot = (int)(_textureBackingEvents % TextureBackingHistoryCapacity);
        var address = resource->Address;
        var size = backingSize ?? resource->TracedBackingSize;
        var mappedBacking = _captureTextureMappedBacking?.Invoke(address, size) ?? default;

        TextureBackingHistory![slot] = new TextureBackingEvent(operation, address, size, resource->Generation,
            resource->Description, writerQueue, Interlocked.Read(ref _presentSuccesses), guestCallSites, mappedBacking);
        _textureBackingEvents++;
    }

    private static void ReportTextureBackingFailure(nint queue, PlanarColorTextureBinding[] textures)
    {
        var history = TextureBackingHistory;
        if (AllowIncompleteOperations)
        {
            var observations = Interlocked.Increment(ref _exploratoryTextureBackingReports);
            if (observations > 4 && (observations & (observations - 1)) != 0)
            {
                return;
            }
        }

        var consumerCallSites = FormatTextureBackingGuestReturns(ReadTextureBackingGuestReturns());

        var snapshot = Array.Empty<TextureBackingEvent>();
        var retained = 0;
        var total = 0L;

        if (history is not null)
        {
            lock (TextureBackingHistoryGate)
            {
                total = _textureBackingEvents;
                retained = (int)Math.Min(total, history.Length);
                snapshot = ArrayPool<TextureBackingEvent>.Shared.Rent(retained);
                var oldest = (int)((total - retained) % history.Length);
                var tail = Math.Min(retained, history.Length - oldest);

                history.AsSpan(oldest, tail).CopyTo(snapshot);
                history.AsSpan(0, retained - tail).CopyTo(snapshot.AsSpan(tail));
            }
        }

        try
        {
            var firstRetained = total - retained;
            var events = snapshot.AsSpan(0, retained);
            var report = new StringBuilder();

            _ = report.AppendLine($"[graphics] Texture backing history: consumerQueue=0x{queue:X}; " +
                                  $"enabled={history is not null}; events={total}; retained={retained}; " +
                                  $"oldestRetained={firstRetained + 1}; guestConsumerRvas={consumerCallSites}.");

            if (history is null)
            {
                _ = report.AppendLine("[graphics] Texture history disabled; live snapshot only. " +
                                      "Set IRX_TEXTURE_BACKING_TRACE=1 for producer history.");
            }

            for (var slot = 0; slot < textures.Length; slot++)
            {
                var source = textures[slot].Source;

                if (!IsResource(source.Resource) || ((ResourceObject*)source.Resource)->Generation != source.Generation)
                {
                    _ = report.AppendLine(
                        $"[graphics] Texture backing input {slot} no longer has a live resource generation.");

                    continue;
                }

                var resource = (ResourceObject*)source.Resource;
                var description = resource->Description;

                var size = ResourceFootprint(description, out var footprint)
                    ? footprint.Size
                    : 0;
                var (mappedBacking, mappingStatus) = _describeTextureMappedBacking?.Invoke(resource->Address, size) ??
                                                     (_captureTextureMappedBacking?.Invoke(resource->Address, size) ?? default,
                                                         "unspecified");

                var readiness = GetSampledTextureReadiness(textures[slot], queue);
                _ = report.AppendLine($"[graphics] Texture backing input: slot={slot}; descriptor={source.Token}; " +
                                      $"generation={resource->Generation}; address=0x{resource->Address:X}; " +
                                      $"host=0x{resource->HostResource:X}; bytes={size}; readiness={readiness}; " +
                                      $"format={description.Format}; flags=0x{description.Flags:X}; " +
                                      $"writerQueue=0x{GetResourceWriterQueue(source.Resource):X}; " +
                                      $"mappingStatus={mappingStatus}; mappedBacking={FormatMappedBacking(mappedBacking)}.");

                var memory = default(DescriptorMemoryInformation);
                var memoryInfoBytes = (nuint)sizeof(DescriptorMemoryInformation);

                if (resource->Address <= (ulong)nint.MaxValue &&
                    QueryDescriptorMemory((nint)resource->Address, &memory, memoryInfoBytes) == memoryInfoBytes)
                {
                    _ = report.AppendLine($"[graphics] Texture backing memory: slot={slot}; " +
                                          $"type=0x{memory.Type:X}; state=0x{memory.State:X}; protect=0x{memory.Protect:X}; " +
                                          $"allocation=0x{memory.AllocationBase:X}; " +
                                          $"region=0x{memory.BaseAddress:X}+0x{memory.RegionSize:X}.");
                }

                AppendTextureBackingMatches(report, events, firstRetained, resource->Generation, resource->Address,
                    size, mappedBacking);
            }

            Console.Error.Write(report.ToString());
        }
        finally
        {
            if (history is not null)
            {
                ArrayPool<TextureBackingEvent>.Shared.Return(snapshot, true);
            }
        }
    }

    private static void AppendTextureBackingMatches(StringBuilder report, ReadOnlySpan<TextureBackingEvent> history,
        long firstRetained, long generation, ulong address, ulong size, ImmutableArray<MappedBackingRun> mappedBacking)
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
            ref readonly var entry = ref history[index];
            var same = entry.Generation == generation;

            if ((same && counts[sameGeneration] == maximum) ||
                (!same && counts[exactBacking] == maximum && counts[overlap] == maximum))
            {
                continue;
            }

            var virtualOverlap = OverlapsTextureBacking(address, size, entry);
            var physicalMatch = CompareMappedBacking(mappedBacking, entry.MappedBacking);
            var relation = (same, physicalMatch, virtualOverlap) switch
            {
                (true, _, _) => sameGeneration,
                (_, TextureBackingMatch.Exact, _) => exactBacking,
                (_, TextureBackingMatch.Overlap, _) or (_, _, true) => overlap,
                _ => -1
            };

            if (relation >= 0 && counts[relation] < maximum)
            {
                matches[relation * maximum + counts[relation]++] = (index, virtualOverlap, physicalMatch);
            }
        }

        for (var pass = 0; pass < relationCount; pass++)
        {
            var relation = pass == sameGeneration ? "generation" : pass == exactBacking ? "exact-backing" : "overlap";

            foreach (var match in matches.Slice(pass * maximum, counts[pass]))
            {
                ref readonly var entry = ref history[match.Index];
                var description = entry.Description;
                var callSites = entry.GuestCallSites;

                _ = report.AppendLine(
                    $"[graphics] Texture backing event: relation={relation}; order={firstRetained + match.Index + 1}; presents={entry.Presents}; "
                    +
                    $"operation={entry.Operation}; generation={entry.Generation}; address=0x{entry.Address:X}; bytes={entry.Size}; "
                    +
                    $"extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; " +
                    $"format={description.Format}; flags=0x{description.Flags:X}; layout=0x{description.Layout:X}; " +
                    $"writerQueue=0x{entry.WriterQueue:X}; guestReturnRva=0x{callSites[0]:X}; " +
                    $"guestCallerRvas={FormatTextureBackingGuestReturns(callSites)}; " +
                    $"virtualOverlap={match.VirtualOverlap}; physicalMatch={match.PhysicalMatch}; " +
                    $"mappedBacking={FormatMappedBacking(entry.MappedBacking)}.");
            }

            _ = report.AppendLine($"[graphics] Texture backing pass={pass}; matches={counts[pass]}; limit={maximum}.");
        }
    }

    private static bool OverlapsTextureBacking(ulong address, ulong size, TextureBackingEvent entry)
    {
        if (entry.Address >= address)
        {
            return entry.Address == address || entry.Address - address < size;
        }

        return address - entry.Address < entry.Size;
    }

    private static TextureBackingMatch CompareMappedBacking(ImmutableArray<MappedBackingRun> current,
        ImmutableArray<MappedBackingRun> previous)
    {
        return PhysicalBackingRanges.Compare(current, previous);
    }

    private static string FormatMappedBacking(ImmutableArray<MappedBackingRun> backing)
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
                _ = formatted.Append(',');
            }

            _ = formatted.Append($"{run.SectionId}:0x{run.ByteOffset:X}+0x{run.ByteLength:X}");
        }

        return formatted.ToString();
    }
}
