// /*
//  * @file HostValidation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\HostValidation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const ulong MaximumDiagnosticMessages = 32;

    private const int MaximumDiagnosticMessageBytes = 65536;

    private static readonly Guid HostDebugId = new(g: "344488b7-6846-474b-b989-f027448245e0");

    private static readonly Guid HostInfoQueueId = new(g: "0742a90b-c387-483f-b946-30a7e4e61458");

    private static int _hostValidationStarted;

    private static int _r3BoundaryReported;

    // Only instrument opt-in validation runs; static operation names are allocation-free.
    private static readonly bool TraceHostRecording
        = Environment.GetEnvironmentVariable(variable: "IRX_D3D12_DEBUG") == "1";

    // The host debug layer must be enabled before the first host device is created.
    // This also supports checkouts that never installed the R2 InitializeHost hook.
    static ConsoleGraphicsDevice()
    {
        EnableHostValidation();
    }

    [LibraryImport(libraryName: "d3d12.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int D3D12GetDebugInterface(
        Guid* iid,
        nint* output);

    private static void ReportR3BoundaryOnce()
    {
        if (Volatile.Read(location: ref _r3BoundaryReported) == 0
            && Interlocked.Exchange(
                location1: ref _r3BoundaryReported,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value: "[graphics] IRX-GFX-CLOSE-R3 active: typed Windows clear and close dispatch.");
        }
    }

    private static void EnableHostValidation()
    {
        if (!OperatingSystem.IsWindows()
            || Environment.GetEnvironmentVariable(variable: "IRX_D3D12_DEBUG") != "1"
            || Interlocked.Exchange(
                location1: ref _hostValidationStarted,
                value: 1)
            != 0)
        {
            return;
        }

        var iid = HostDebugId;

        nint debug = 0;

        var resultCode = D3D12GetDebugInterface(
            iid: &iid,
            output: &debug);

        if (resultCode < 0 || debug == 0)
        {
            Console.Error.WriteLine(
                value: $"[graphics] D3D12 debug layer unavailable: 0x{resultCode:X8}. Install Windows Graphics Tools.");

            return;
        }

        try
        {
            // Windows ID3D12Debug::EnableDebugLayer, before device creation.
            ((delegate* unmanaged[Stdcall]<nint, void>)Slot(
                value: debug,
                index: 3))(debug);

            Console.Error.WriteLine(value: "[graphics] D3D12 debug layer enabled (CPU validation).");
        }
        finally
        {
            _ = HostRelease(value: debug);
        }
    }

    private static void RecordHostGpuCommand(
        nint self,
        string operation)
    {
        if (!TraceHostRecording && !SkipEmptyDrawSegments && !ReuseStateOnlyMemorySegments)
        {
            return;
        }

        var state = StateFor(self: self);
        state.HasHostGpuWork = true;

        if (!TraceHostRecording)
        {
            return;
        }

        state.LastHostCommand = operation;
        state.HostCommandCount++;
    }

    private static void ReportHostCloseFailure(
        nint self,
        int resultCode,
        string boundary)
    {
        var count = CommandStates.TryGetValue(
            key: self,
            value: out var state)
            ? state.MemoryBoundaries.Count
            : 0;

        Console.Error.WriteLine(
            value:
            $"[graphics] Host Close failed: HRESULT=0x{resultCode:X8}, guest=0x{self:X}, host=0x{Host(value: self):X}, kind={*(uint*)(self + 0x10)}, segment={count}, boundary={boundary}.");

        if (state != null)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] R3 host recording: last={state.LastHostCommand ?? "none"}, tracedCalls={state.HostCommandCount}, boundaryCount={state.MemoryBoundaries.Count}.");
        }

        ReportHostValidationMessages();
    }

    private static void ReportHostValidationMessages()
    {
        if (_host == null)
        {
            return;
        }

        var device = (nint)_host;
        var iid = HostInfoQueueId;

        nint queue = 0;

        var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
            value: device,
            index: 0);

        if (query(
                device,
                &iid,
                &queue)
            < 0
            || queue == 0)
        {
            Console.Error.WriteLine(value: "[graphics] No D3D12 information queue; rerun with IRX_D3D12_DEBUG=1.");

            return;
        }

        try
        {
            // Device-wide queue: other recording threads can contribute messages.
            var available = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: queue,
                index: 9))(queue);

            var getMessage = (delegate* unmanaged[Stdcall]<nint, ulong, HostDebugMessage*, nuint*, int>)Slot(
                value: queue,
                index: 5);

            Console.Error.WriteLine(
                value:
                $"[graphics] D3D12 device-wide validation messages: {available}; showing up to {MaximumDiagnosticMessages} most recent.");

            for (var index = available > MaximumDiagnosticMessages
                     ? available - MaximumDiagnosticMessages
                     : 0;
                 index < available;
                 index++)
            {
                nuint bytes = 0;

                if (getMessage(
                        queue,
                        index,
                        null,
                        &bytes)
                    < 0
                    || bytes < (nuint)sizeof(HostDebugMessage)
                    || bytes > MaximumDiagnosticMessageBytes)
                {
                    continue;
                }

                var message = (HostDebugMessage*)NativeMemory.Alloc(byteCount: bytes);

                if (message == null)
                {
                    break;
                }

                try
                {
                    if (getMessage(
                            queue,
                            index,
                            message,
                            &bytes)
                        >= 0
                        && message->Description != 0
                        && message->DescriptionBytes > 0
                        && message->DescriptionBytes <= MaximumDiagnosticMessageBytes)
                    {
                        var description = Marshal
                            .PtrToStringAnsi(
                                ptr: message->Description,
                                len: checked((int)message->DescriptionBytes))
                            ?.TrimEnd(trimChar: '\0');

                        Console.Error.WriteLine(
                            value:
                            $"[graphics] D3D12 validation: id={message->Id}, severity={message->Severity}, category={message->Category}: {description}");
                    }
                }
                finally
                {
                    NativeMemory.Free(ptr: message);
                }
            }
        }
        finally
        {
            _ = HostRelease(value: queue);
        }
    }
}
