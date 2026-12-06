// /*
//  * @file OptionalMethods.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\OptionalMethods.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CachedGraphicsPipelineSlot = 57;

    private const int CachedComputePipelineSlot = 67;

    private const int DebugErrorFilterSlot = 69;

    private const int LastCachedPipelineCaptureCall = 32_768;

    private static long _cachedGraphicsPipelineCalls;

    private static long _cachedComputePipelineCalls;

    private static void RegisterOptionalDeviceMethods(
        nint* device)
    {
        device[CachedGraphicsPipelineSlot] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)&CreateCachedGraphicsPipeline;

        device[CachedComputePipelineSlot] =
            (nint)(delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)&CreateCachedComputePipeline;

        device[DebugErrorFilterSlot] = (nint)(delegate* unmanaged[Stdcall]<int>)&IgnoreDebugErrorFilter;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateCachedGraphicsPipeline(
        nint self,
        nint description,
        Guid* iid,
        nint* output)
    {
        return TryCreateCachedEntityMaskPipeline(
            address: description,
            iid: iid,
            output: output,
            result: out var result)
            ? result
            : RejectCachedPipeline(
                slot: CachedGraphicsPipelineSlot,
                description: description,
                output: output,
                counter: ref _cachedGraphicsPipelineCalls);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateCachedComputePipeline(
        nint self,
        nint description,
        Guid* iid,
        nint* output)
    {
        return
            TryCreateCachedComputePipeline(
                address: description,
                iid: iid,
                output: output,
                result: out var result)
                ? result
                : RejectCachedPipeline(
                    slot: CachedComputePipelineSlot,
                    description: description,
                    output: output,
                    counter: ref _cachedComputePipelineCalls);
    }

    private static int RejectCachedPipeline(
        int slot,
        nint description,
        nint* output,
        ref long counter)
    {
        if (output != null)
        {
            *output = 0;
        }

        var calls = Interlocked.Increment(location: ref counter);
        var graphics = slot == CachedGraphicsPipelineSlot;
        var sampled = calls <= 4 || (calls & (calls - 1)) == 0;
        var captureSample = sampled && calls <= LastCachedPipelineCaptureCall;

        if (sampled)
        {
            Console.WriteLine(
                value:
                $"[graphics] Cached pipeline slot 0x{slot * 8:X}: graphics={graphics}; call={calls}; translation unavailable; HRESULT=0x80004001.");
        }

        if (CachedPipelineCapturePath is not null && (graphics || captureSample))
        {
            CaptureCachedPipeline(
                address: description,
                graphics: graphics,
                call: calls,
                sampled: captureSample);
        }

        return NotImplemented;
    }

    // Upstream ignores this debug-only setting; the Windows x64 ABI permits unused arguments.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IgnoreDebugErrorFilter()
    {
        return 0;
    }

    private static void ValidateOptionalDeviceRegistration(
        nint* device)
    {
        if (device[CachedGraphicsPipelineSlot]
            != (nint)(delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)&CreateCachedGraphicsPipeline
            || device[CachedComputePipelineSlot]
            != (nint)(delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)&CreateCachedComputePipeline
            || device[DebugErrorFilterSlot] != (nint)(delegate* unmanaged[Stdcall]<int>)&IgnoreDebugErrorFilter)
        {
            throw new InvalidOperationException(
                message: "Optional device ABI registration failed (0x1C8, 0x218 or 0x228).");
        }
    }

    private static string? OptionalDeviceStatus(
        string kind,
        int index)
    {
        if (kind != "device")
        {
            return null;
        }

        return index switch
        {
            CachedGraphicsPipelineSlot => "registered-verified-entity-mask-subset",
            CachedComputePipelineSlot => "registered-verified-archive-subset",
            DebugErrorFilterSlot => "registered-debug-noop",
            var _ => null
        };
    }

    private static void VerifyOptionalDeviceAbi(
        nint* device)
    {
        foreach (var slot in new[] { CachedGraphicsPipelineSlot, CachedComputePipelineSlot })
        {
            var reject = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)device[slot];
            var output = (nint)123;

            // A failed diagnostic read must preserve the rejection ABI.
            if (reject(
                    0,
                    1,
                    null,
                    &output)
                != NotImplemented
                || output != 0
                || reject(
                    0,
                    0,
                    null,
                    null)
                != NotImplemented)
            {
                throw new InvalidOperationException(
                    message: $"Optional pipeline rejection ABI failed at 0x{slot * 8:X}.");
            }
        }

        var ignore = (delegate* unmanaged[Stdcall]<int>)device[DebugErrorFilterSlot];

        if (ignore() != 0)
        {
            throw new InvalidOperationException(message: "Debug error filter ABI failed.");
        }

        // These probes run before title execution and must not consume its initial log budget.
        Interlocked.Exchange(
            location1: ref _cachedGraphicsPipelineCalls,
            value: 0);

        Interlocked.Exchange(
            location1: ref _cachedComputePipelineCalls,
            value: 0);

        Console.WriteLine(value: "[graphics-probe] Optional device rejection and debug filter ABI passed.");
    }
}
