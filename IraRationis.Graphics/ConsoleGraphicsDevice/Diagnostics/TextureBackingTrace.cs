/*
 * @file TextureBackingTrace.cs
 * @description Records bounded guest texture histories for unresolved GPU texture reads.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using IraRationis.Graphics.Diagnostics.Models;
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
        D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

    private static readonly TextureBackingEvent[]? TextureBackingHistory =
        Environment.GetEnvironmentVariable("IRX_TEXTURE_BACKING_TRACE") == "1"
            ? new TextureBackingEvent[TextureBackingHistoryCapacity]
            : null;

    private static readonly Lock TextureBackingHistoryGate = new();
    private static long _textureBackingEvents;
    private static nuint _textureTraceImageBase;
    private static uint _textureTraceImageBytes;
    private static Func<ulong, ulong, ImmutableArray<MappedBackingRun>>? _captureTextureMappedBacking;
    private static Func<ulong, ulong, (ImmutableArray<MappedBackingRun> Runs, string Status)>? _describeTextureMappedBacking;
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
        TextureGuestCallSites guestCallSites = default)
    {
        var slot = (int)(_textureBackingEvents % TextureBackingHistoryCapacity);
        var address = resource->Address;
        var size = resource->TracedBackingSize;
        var mappedBacking = _captureTextureMappedBacking?.Invoke(address, size) ?? default;

        TextureBackingHistory![slot] = new TextureBackingEvent(operation, address, size, resource->Generation,
            resource->Description, writerQueue, Interlocked.Read(ref _presentSuccesses), guestCallSites, mappedBacking);
        _textureBackingEvents++;
    }

    private static void ReportTextureBackingFailure(nint queue, PlanarColorTextureBinding[] textures)
    {
        if (TextureBackingHistory is not { } history)
        {
            return;
        }

        var consumerCallSites = FormatTextureBackingGuestReturns(ReadTextureBackingGuestReturns());

        lock (TextureBackingHistoryGate)
        {
            var firstRetained = Math.Max(0, _textureBackingEvents - TextureBackingHistoryCapacity);
            Console.Error.WriteLine($"[graphics] Texture backing history: consumerQueue=0x{queue:X}; " +
                                    $"events={_textureBackingEvents}; oldestRetained={firstRetained + 1}; " +
                                    $"guestConsumerRvas={consumerCallSites}.");

            for (var slot = 0; slot < textures.Length; slot++)
            {
                var source = textures[slot].Source;

                var resource = (ResourceObject*)source.Resource;

                var description = resource->Description;

                var size = ResourceFootprint(description, out var footprint)
                    ? footprint.Size
                    : 0;
                var (mappedBacking, mappingStatus) = _describeTextureMappedBacking?.Invoke(resource->Address, size) ??
                    (_captureTextureMappedBacking?.Invoke(resource->Address, size) ?? default, "unspecified");

                Console.Error.WriteLine($"[graphics] Texture backing input: slot={slot}; descriptor={source.Token}; " +
                                        $"generation={resource->Generation}; address=0x{resource->Address:X}; " +
                                        $"format={description.Format}; flags=0x{description.Flags:X}; " +
                                        $"writerQueue=0x{GetResourceWriterQueue(source.Resource):X}; " +
                                        $"mappingStatus={mappingStatus}; mappedBacking={FormatMappedBacking(mappedBacking)}.");

                ReportTextureBackingEvents(history, firstRetained, resource->Address, size, mappedBacking);
            }
        }
    }

    private static void ReportTextureBackingEvents(TextureBackingEvent[] history, long firstRetained, ulong address,
        ulong size, ImmutableArray<MappedBackingRun> mappedBacking)
    {
        // O(history capacity) with a fixed mapped-run limit. Only the most recent matches are logged.
        var reported = 0;

        for (var index = _textureBackingEvents - 1; index >= firstRetained && reported < MaximumBackingEventsPerSource;
             index--)
        {
            var entry = history[(int)(index % TextureBackingHistoryCapacity)];
            var virtualOverlap = OverlapsTextureBacking(address, size, entry);
            var physicalMatch = CompareMappedBacking(mappedBacking, entry.MappedBacking);

            if (!virtualOverlap && physicalMatch is not (TextureBackingMatch.Overlap or TextureBackingMatch.Exact))
            {
                continue;
            }

            var description = entry.Description;
            var callSites = entry.GuestCallSites;

            Console.Error.WriteLine($"[graphics] Texture backing event: order={index + 1}; presents={entry.Presents}; " +
                                    $"operation={entry.Operation}; generation={entry.Generation}; address=0x{entry.Address:X}; bytes={entry.Size}; " +
                                    $"extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; " +
                                    $"format={description.Format}; flags=0x{description.Flags:X}; layout=0x{description.Layout:X}; " +
                                    $"writerQueue=0x{entry.WriterQueue:X}; guestReturnRva=0x{callSites[0]:X}; " +
                                    $"guestCallerRvas={FormatTextureBackingGuestReturns(callSites)}; " +
                                    $"virtualOverlap={virtualOverlap}; physicalMatch={physicalMatch}; " +
                                    $"mappedBacking={FormatMappedBacking(entry.MappedBacking)}.");
            reported++;
        }

        Console.Error.WriteLine($"[graphics] Texture backing matches reported={reported}; limit={MaximumBackingEventsPerSource}.");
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
        if (current.IsDefaultOrEmpty || previous.IsDefaultOrEmpty)
        {
            return TextureBackingMatch.Unavailable;
        }

        if (current.AsSpan().SequenceEqual(previous.AsSpan()))
        {
            return TextureBackingMatch.Exact;
        }

        foreach (var source in current)
        {
            foreach (var candidate in previous)
            {
                if (source.SectionId == candidate.SectionId &&
                    source.ByteOffset < candidate.ByteOffset + candidate.ByteLength &&
                    candidate.ByteOffset < source.ByteOffset + source.ByteLength)
                {
                    return TextureBackingMatch.Overlap;
                }
            }
        }

        return TextureBackingMatch.Different;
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
