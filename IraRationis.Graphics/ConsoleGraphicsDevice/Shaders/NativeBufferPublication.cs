// Independently authored IRX CPU-authoritative bulk buffer publication.

using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string BufferPublicationVariable = "IRX_BATCH_BUFFER_PUBLICATION";

    private const string BufferPublicationDisabledValue = "0";

    private const string BufferPublicationNativeLibrary = "irx-native";

    private const string PatternPublicationEntryPoint = "IrxTryPublishBufferPattern";

    private const string MaskedPublicationEntryPoint = "IrxTryPublishMaskedBuffer";

    private const int MaximumPublicationPatternWords = 4;

    private const int PublicationBitsPerByte = 8;

    private const int PublicationBitsPerMask = sizeof(ulong) * PublicationBitsPerByte;

    private const int PublicationRefused = 0;

    private const int PublicationCompleted = 1;

    private static readonly bool BatchBufferPublicationEnabled =
        Environment.GetEnvironmentVariable(variable: BufferPublicationVariable) != BufferPublicationDisabledValue;

    private static int _bufferPublicationUnavailable;

    private static long _bufferPublicationPatterns;

    private static long _bufferPublicationRecords;

    private static long _bufferPublicationMasks;

    private static long _bufferPublicationMaskWords;

    private static long _bufferPublicationLegacyCalls;

    private static long _bufferPublicationRefusals;

    private static long _bufferPublicationTicks;

    [DllImport(
         dllName: BufferPublicationNativeLibrary,
         EntryPoint = PatternPublicationEntryPoint,
         ExactSpelling = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.ApplicationDirectory)]
    private static extern int PublishBufferPatternNative(
        nuint address,
        nuint capacity,
        uint* pattern,
        nuint patternWords,
        nuint count,
        nuint strideWords);

    [DllImport(
         dllName: BufferPublicationNativeLibrary,
         EntryPoint = MaskedPublicationEntryPoint,
         ExactSpelling = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.ApplicationDirectory)]
    private static extern int PublishMaskedBufferNative(
        nuint address,
        nuint capacity,
        uint* source,
        nuint words,
        ulong* masks,
        nuint maskCount);

    // Call only while the existing HostResourceGate is held and the view's
    // descriptor, generation and CPU ownership have been revalidated.
    // A placed mapped store may use the separate HLE mapping lease instead.
    private static bool HasStableOwnedBufferPublication(
        in CpuBufferView view)
    {
        return HasCurrentCpuBufferPublication(view: view)
            && HasOwnedTextureBacking(resource: (ResourceObject*)view.Resource);
    }

    private static bool HasCurrentCpuBufferPublication(
        in CpuBufferView view)
    {
        if (view.Resource == 0 || view.Bytes <= 0 || !IsResource(value: view.Resource))
        {
            return false;
        }

        var resource = (ResourceObject*)view.Resource;

        return resource->Generation == view.Generation
            && resource->HostResource == 0
            && resource->HostWriterQueue == 0
            && view.Address >= resource->Address
            && view.Address - resource->Address <= resource->Description.Width
            && (ulong)view.Bytes <= resource->Description.Width - (view.Address - resource->Address);
    }

    private static bool CanUseBatchBufferPublication()
    {
        return BatchBufferPublicationEnabled
            && Volatile.Read(location: ref _bufferPublicationUnavailable) == 0;
    }

    private static bool InterpretBufferPublicationResult(
        int result,
        long started)
    {
        _ = Interlocked.Add(
            location1: ref _bufferPublicationTicks,
            value: Stopwatch.GetTimestamp() - started);

        if (result == PublicationCompleted)
        {
            return true;
        }

        if (result == PublicationRefused)
        {
            _ = Interlocked.Increment(location: ref _bufferPublicationRefusals);

            return false;
        }

        // A native fault can occur after partial publication. Do not replay or
        // mark the dispatch complete. Preserve the existing queue failure contract.
        throw new InvalidOperationException(message: "Guarded buffer publication failed during a write.");
    }

    private static bool TryPublishBufferPattern(
        in CpuBufferView view,
        ReadOnlySpan<uint> pattern,
        uint count,
        uint strideWords,
        bool mappedLease)
    {
        if (!CanUseBatchBufferPublication()
            || (mappedLease
                ? view.Resource != 0 && !HasCurrentCpuBufferPublication(view: view)
                : !HasStableOwnedBufferPublication(view: view))
            || view.Bytes <= 0
            || view.Address > (ulong)nint.MaxValue
            || pattern.Length is < 1 or > MaximumPublicationPatternWords
            || count == 0
            || strideWords < (uint)pattern.Length)
        {
            return false;
        }

        var capacityWords = (uint)view.Bytes / sizeof(uint);

        if ((uint)pattern.Length > capacityWords
            || count - 1 > (capacityWords - (uint)pattern.Length) / strideWords)
        {
            return false;
        }

        var started = Stopwatch.GetTimestamp();
        int result;

        try
        {
            fixed (uint* source = pattern)
            {
                result = PublishBufferPatternNative(
                    address: (nuint)view.Address,
                    capacity: (nuint)view.Bytes,
                    pattern: source,
                    patternWords: (nuint)pattern.Length,
                    count: count,
                    strideWords: strideWords);
            }
        }
        catch (EntryPointNotFoundException)
        {
            DisableUnavailableBufferPublication();

            return false;
        }

        if (!InterpretBufferPublicationResult(
                result: result,
                started: started))
        {
            return false;
        }

        _ = Interlocked.Increment(location: ref _bufferPublicationPatterns);

        _ = Interlocked.Add(
            location1: ref _bufferPublicationRecords,
            value: count);

        return true;
    }

    private static bool TryPublishOwnedBufferMask(
        in CpuBufferView view,
        ReadOnlySpan<uint> words,
        ReadOnlySpan<ulong> masks)
    {
        if (!CanUseBatchBufferPublication()
            || !HasStableOwnedBufferPublication(view: view)
            || words.IsEmpty
            || view.Address > (ulong)nint.MaxValue
            || words.Length > view.Bytes / sizeof(uint)
            || masks.Length != (words.Length - 1) / PublicationBitsPerMask + 1)
        {
            return false;
        }

        var tail = words.Length % PublicationBitsPerMask;

        if (tail != 0 && masks[^1] >> tail != 0)
        {
            throw new InvalidOperationException(message: "Buffer publication mask exceeds its source extent.");
        }

        var started = Stopwatch.GetTimestamp();
        int result;

        try
        {
            fixed (uint* source = words)
            {
                fixed (ulong* mask = masks)
                {
                    result = PublishMaskedBufferNative(
                        address: (nuint)view.Address,
                        capacity: (nuint)view.Bytes,
                        source: source,
                        words: (nuint)words.Length,
                        masks: mask,
                        maskCount: (nuint)masks.Length);
                }
            }
        }
        catch (EntryPointNotFoundException)
        {
            DisableUnavailableBufferPublication();

            return false;
        }

        if (!InterpretBufferPublicationResult(
                result: result,
                started: started))
        {
            return false;
        }

        _ = Interlocked.Increment(location: ref _bufferPublicationMasks);

        _ = Interlocked.Add(
            location1: ref _bufferPublicationMaskWords,
            value: words.Length);

        return true;
    }

    private static void DisableUnavailableBufferPublication()
    {
        if (Interlocked.Exchange(
                location1: ref _bufferPublicationUnavailable,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value: "[graphics] IRX-BUFFER-PUBLISH native export unavailable; using legacy guarded writes.");
        }
    }

    private static void ReportBufferPublicationMetrics()
    {
        var elapsedMs = Interlocked.Read(location: ref _bufferPublicationTicks) * 1000.0 / Stopwatch.Frequency;

        LogPerformance(
            message: $"[performance] IRX-BUFFER-PUBLISH enabled={CanUseBatchBufferPublication()}; "
            + $"patternBatches={Interlocked.Read(location: ref _bufferPublicationPatterns)}; "
            + $"patternRecords={Interlocked.Read(location: ref _bufferPublicationRecords)}; "
            + $"maskBatches={Interlocked.Read(location: ref _bufferPublicationMasks)}; "
            + $"maskSourceWords={Interlocked.Read(location: ref _bufferPublicationMaskWords)}; "
            + $"legacyCalls={Interlocked.Read(location: ref _bufferPublicationLegacyCalls)}; "
            + $"preflightRefusals={Interlocked.Read(location: ref _bufferPublicationRefusals)}; nativeMs={elapsedMs:F3}.");
    }
}
