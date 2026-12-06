// /*
//  * @file RuntimeBridgeDiagnostics.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeDiagnostics.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics.Models;
using IraRationis.Loader.Images;
using IraRationis.PE.Models;
using BridgeCallbacks = IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeCallbacks.RuntimeBridgeCallbacks;
using BridgeTrace = IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeTrace.RuntimeBridgeTrace;

namespace IraRationis.HLE.Runtime.Diagnostics;

public sealed class RuntimeBridgeDiagnostics : IHostFunctionObserver, IDisposable
{
    private static RuntimeBridgeDiagnostics? _active;

    private readonly RuntimeBridgeAbiPolicy _abi;

    private readonly Func<string> _captureCaller;

    private readonly BridgeTrace _trace;

    private int _disposed;

    private RuntimeBridgeImage[] _images = [];

    private int _unverifiedRuntimeReported;

    private RuntimeBridgeDiagnostics(
        TextWriter writer,
        RuntimeBridgeOptions options)
    {
        _trace = new BridgeTrace(
            writer: writer,
            perOperationLimit: options.PerOperationLimit);

        _abi = RuntimeBridgeAbiPolicy.Capture();

        _captureCaller = () =>
            Escape(value: RuntimeBridgeCallSite.Capture(images: Volatile.Read(location: ref _images)));
    }

    internal static RuntimeBridgeDiagnostics? Active
    {
        get
        {
            return Volatile.Read(location: ref _active);
        }
    }

    public void Dispose()
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            if (Interlocked.Exchange(
                    location1: ref _disposed,
                    value: 1)
                == 0)
            {
                Interlocked.CompareExchange(
                    location1: ref _active,
                    value: null,
                    comparand: this);

                _trace.WriteSummary();
            }
        }
        finally
        {
            errorState.Restore();
        }
    }

    public nuint Observe(
        string library,
        ImportSymbol symbol,
        nuint address)
    {
        if (Active != this || address == 0 || symbol.Name is not { } name)
        {
            return address;
        }

        return (nuint)BridgeCallbacks.ObserveHostFunction(
            library: library,
            name: name,
            target: (nint)address);
    }

    public static RuntimeBridgeDiagnostics? Begin(
        TextWriter writer,
        RuntimeBridgeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(argument: writer);

        options ??= RuntimeBridgeOptions.FromEnvironment();

        if (!options.Enabled)
        {
            return null;
        }

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException(message: "Runtime bridge diagnostics require Windows x64.");
        }

        if (options.PerOperationLimit is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(options),
                message: "The diagnostic limit must be between 1 and 4096.");
        }

        var session = new RuntimeBridgeDiagnostics(
            writer: writer,
            options: options);

        if (Interlocked.CompareExchange(
                location1: ref _active,
                value: session,
                comparand: null) is not null)
        {
            throw new InvalidOperationException(message: "A runtime bridge diagnostic session is already active.");
        }

        session._trace.Note(
            details:
            $"enabled=True; perOperationLimit={options.PerOperationLimit}; scope=title-import-and-observed-loader-calls; runtimeCalls=InitializeApiImpl,InitializeApiImplEx,InitializeApiImplEx2,QueryApiImpl; optionsContents=opaque; returnedInterfaces=unwrapped");

        session._trace.Note(
            details:
            $"privateAbiVerified={session._abi.Verified}; runtimeFileSha256={session._abi.Fingerprint}; exportRvaChecks=True");

        return session;
    }

    public void RegisterImages(
        IEnumerable<LoadedImage> images)
    {
        ArgumentNullException.ThrowIfNull(argument: images);

        Volatile.Write(
            location: ref _images,
            value: images
                .Select(
                    selector: image => new RuntimeBridgeImage(
                        Name: Path.GetFileName(path: image.Path),
                        BaseAddress: image.BaseAddress,
                        Size: image.Info.SizeOfImage))
                .ToArray());
    }

    public void DescribeContext(
        string titlePath)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            _trace.Note(details: RuntimeBridgeContext.Describe(titlePath: titlePath));
        }
        catch
        {
            _trace.Note(details: "hostContext=unavailable");
        }
        finally
        {
            errorState.Restore();
        }
    }

    internal static RuntimeBridgeCall BeginLoad(
        nint name,
        bool unicode,
        uint flags)
    {
        var session = Active;

        if (session is null)
        {
            return default(RuntimeBridgeCall);
        }

        try
        {
            var readable = unicode
                ? RuntimeBridgeMemoryReader.TryReadUtf16(
                    address: name,
                    maxChars: 512,
                    value: out var requested)
                : RuntimeBridgeMemoryReader.TryReadAnsi(
                    address: name,
                    maxChars: 512,
                    value: out requested);

            return readable && IsRuntimeModule(path: requested)
                ? session.BeginCall(
                    operation: RuntimeBridgeOperation.LibraryLoad,
                    details: $"requested={Escape(value: requested)}; flags=0x{flags:X8}")
                : default(RuntimeBridgeCall);
        }
        catch
        {
            return default(RuntimeBridgeCall);
        }
    }

    internal static RuntimeBridgeCall BeginLookup(
        nint module,
        nint name)
    {
        var session = Active;

        if (session is null)
        {
            return default(RuntimeBridgeCall);
        }

        try
        {
            var path = RuntimeBridgeNativeMethods.GetModulePath(module: module);

            if (path is null || !IsRuntimeModule(path: path))
            {
                return default(RuntimeBridgeCall);
            }

            var requested = (nuint)name <= ushort.MaxValue
                ? $"ordinal:{(nuint)name}"
                : RuntimeBridgeMemoryReader.TryReadAnsi(
                    address: name,
                    maxChars: 256,
                    value: out var export)
                    ? Escape(value: export)
                    : "unreadable";

            return session.BeginCall(
                operation: RuntimeBridgeOperation.ExportLookup,
                details: $"module=0x{module:X}; modulePath={Escape(value: path)}; export={requested}");
        }
        catch
        {
            return default(RuntimeBridgeCall);
        }
    }

    internal static RuntimeBridgeCall BeginInitialization(
        RuntimeBridgeOperation operation,
        ulong firstVersion,
        ulong secondVersion,
        ulong flags = 0,
        nint options = 0)
    {
        try
        {
            return Active?.BeginCall(
                    operation: operation,
                    details:
                    $"version1=0x{firstVersion:X16}; version2=0x{secondVersion:X16}; flags=0x{flags:X16}; options=0x{options:X}")
                ?? default(RuntimeBridgeCall);
        }
        catch
        {
            return default(RuntimeBridgeCall);
        }
    }

    internal static RuntimeBridgeCall BeginQuery(
        nint provider,
        nint requestedInterface,
        nint output)
    {
        try
        {
            var session = Active;

            if (session is null)
            {
                return default(RuntimeBridgeCall);
            }

            var providerReadable = RuntimeBridgeMemoryReader.TryReadGuid(
                address: provider,
                value: out var providerIdentifier);

            var interfaceReadable =
                RuntimeBridgeMemoryReader.TryReadGuid(
                    address: requestedInterface,
                    value: out var interfaceIdentifier);

            var key = new RuntimeBridgeQueryKey(
                Provider: providerIdentifier,
                RequestedInterface: interfaceIdentifier,
                ProviderReadable: providerReadable,
                InterfaceReadable: interfaceReadable);

            var observation = session._trace.BeginQuery(
                key: key,
                output: output,
                captureCaller: session._captureCaller);

            return new RuntimeBridgeCall(
                Session: session,
                Operation: RuntimeBridgeOperation.QueryApi,
                Id: observation.Id,
                Query: observation);
        }
        catch
        {
            return default(RuntimeBridgeCall);
        }
    }

    internal static void EndLoad(
        RuntimeBridgeCall call,
        nint result,
        int error)
    {
        try
        {
            if (call.Session is { } session)
            {
                var path = result == 0
                    ? null
                    : RuntimeBridgeNativeMethods.GetModulePath(module: result);

                session._trace.End(
                    operation: call.Operation,
                    callId: call.Id,
                    details:
                    $"module=0x{result:X}; succeeded={result != 0}; win32Error={error}; modulePath={Escape(value: path ?? "unavailable")}");
            }
        }
        catch
        {
        }
    }

    internal static nint EndLookup(
        RuntimeBridgeCall call,
        nint module,
        nint name,
        nint result,
        int error,
        nint? explicitReturn = null)
    {
        try
        {
            var returnedAddress = explicitReturn ?? result;

            if (explicitReturn is null
                && Active is { } session
                && result != 0
                && (nuint)name > ushort.MaxValue
                && RuntimeBridgeMemoryReader.TryReadAnsi(
                    address: name,
                    maxChars: 256,
                    value: out var export))
            {
                var path = RuntimeBridgeNativeMethods.GetModulePath(module: module);

                if (path is not null)
                {
                    if (!IsRuntimeModule(path: path))
                    {
                        returnedAddress = BridgeCallbacks.ObserveHostFunction(
                            library: Path.GetFileName(path: path),
                            name: export,
                            target: result);
                    }
                    else if (session._abi.CanObserve(
                                 modulePath: path,
                                 module: module,
                                 export: export,
                                 target: result))
                    {
                        returnedAddress = BridgeCallbacks.ObserveRuntimeExport(
                            name: export,
                            target: result);
                    }
                    else if (RuntimeBridgeAbiPolicy.ExportRva(export: export) != 0
                             && Interlocked.Exchange(
                                 location1: ref session._unverifiedRuntimeReported,
                                 value: 1)
                             == 0)
                    {
                        session._trace.Note(
                            details: "privateAbi=unverified; privateCalls=unwrapped; loaderAndExportObservation=True");
                    }
                }
            }

            call.Session?._trace.End(
                operation: call.Operation,
                callId: call.Id,
                details:
                $"resolved=0x{result:X}; returned=0x{returnedAddress:X}; wrapped={returnedAddress != result}; win32Error={error}");

            return returnedAddress;
        }
        catch
        {
            return explicitReturn ?? result;
        }
    }

    internal static void EndResult(
        RuntimeBridgeCall call,
        int result,
        int error,
        nint output = 0)
    {
        try
        {
            if (call.Session is not { } session)
            {
                return;
            }

            if (call.Query is { } query)
            {
                session._trace.EndQuery(
                    observation: query,
                    result: result,
                    error: error,
                    captureCaller: session._captureCaller);

                return;
            }

            var returnedObject = "notRead";

            if (call.Operation == RuntimeBridgeOperation.QueryApi && result >= 0)
            {
                returnedObject = RuntimeBridgeMemoryReader.TryReadPointer(
                    address: output,
                    value: out var value)
                    ? $"0x{value:X}"
                    : "unreadable";
            }

            session._trace.End(
                operation: call.Operation,
                callId: call.Id,
                details:
                $"hresult=0x{unchecked((uint)result):X8}; succeeded={result >= 0}; win32Error={error}; returnedObject={returnedObject}");
        }
        catch
        {
        }
    }

    internal static void NoteBinding(
        string name,
        nint target,
        nint returned)
    {
        Active?._trace.Note(
            details:
            $"binding={Escape(value: name)}; target=0x{target:X}; returned=0x{returned:X}; wrapped={target != returned}");
    }

    internal static bool IsRuntimeModule(
        string path)
    {
        var separator = Math.Max(
            val1: path.LastIndexOf(value: '/'),
            val2: path.LastIndexOf(value: '\\'));

        return path
            .AsSpan(start: separator + 1)
            .Equals(
                other: "xgameruntime.dll",
                comparisonType: StringComparison.OrdinalIgnoreCase);
    }

    private RuntimeBridgeCall BeginCall(
        RuntimeBridgeOperation operation,
        string details)
    {
        var id = _trace.Begin(
            operation: operation,
            details: details,
            captureCaller: _captureCaller);

        return new RuntimeBridgeCall(
            Session: this,
            Operation: operation,
            Id: id);
    }

    private static string Escape(
        string value)
    {
        return value
            .Replace(
                oldValue: "\\",
                newValue: "\\\\",
                comparisonType: StringComparison.Ordinal)
            .Replace(
                oldValue: ";",
                newValue: "\\u003B",
                comparisonType: StringComparison.Ordinal)
            .Replace(
                oldValue: "\r",
                newValue: "\\r",
                comparisonType: StringComparison.Ordinal)
            .Replace(
                oldValue: "\n",
                newValue: "\\n",
                comparisonType: StringComparison.Ordinal);
    }
}
