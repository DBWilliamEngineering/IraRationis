// /*
//  * @file RuntimeServiceHost.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\RuntimeServiceHost.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.HLE.Runtime.Services.Async;
using IraRationis.HLE.Runtime.Services.Storage.PersistentLocalStorageService;
using IraRationis.HLE.Runtime.Services.Users.LocalUserService;
using IraRationis.HLE.Runtime.Services.Users.Models;

namespace IraRationis.HLE.Runtime.Services;

public sealed unsafe partial class RuntimeServiceHost
{
    private static RuntimeServiceHost? _active;

    private readonly RuntimeBridgeAbiPolicy _abi;

    private readonly Lock _bindingGate = new();

    private readonly Lazy<PersistentLocalStorageService> _storage;

    private readonly Lazy<TitleRuntimeService> _title;

    private readonly RuntimeServiceTrace _trace;

    private readonly Lazy<LocalUserService> _users;

    private nint _moduleReference;

    private nint _query;

    private RuntimeServiceHost(
        RuntimeBridgeAbiPolicy abi,
        TextWriter writer)
    {
        _abi = abi;
        _trace = new RuntimeServiceTrace(writer: writer);
        _users = new Lazy<LocalUserService>(valueFactory: CreateUsers);

        _storage = new Lazy<PersistentLocalStorageService>(
            valueFactory: () => new PersistentLocalStorageService(
                directory: Path.Combine(
                    path1: RuntimeState.CurrentTitle.Storage,
                    path2: "persistent"),
                trace: _trace,
                capacityBytes: RuntimeState.CurrentTitle.StorageBytes));

        _title = new Lazy<TitleRuntimeService>(
            valueFactory: () => new TitleRuntimeService(
                titleId: RuntimeState.CurrentTitle.Id,
                trace: _trace));
    }

    internal static RuntimeServiceHost? Active
    {
        get
        {
            return Volatile.Read(location: ref _active);
        }
    }

    public static RuntimeServiceHost? CreateFromEnvironment(
        TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (Environment.GetEnvironmentVariable(variable: "IRX_RUNTIME_LOCAL_SERVICES") != "1")
        {
            return null;
        }

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException(message: "Local runtime services require Windows x64.");
        }

        var abi = RuntimeBridgeAbiPolicy.Capture();

        if (!abi.AdmittedForLocalServices)
        {
            throw new NotSupportedException(
                message:
                $"The installed runtime ABI is not admitted for local services. Fingerprint={abi.Fingerprint}. "
                + $"Only the known 9681 candidate supports explicit testing via {RuntimeBridgeAbiPolicy.CandidateEnvironmentName}=1.");
        }

        if (abi.Candidate9681Enabled)
        {
            writer.WriteLine(
                value: "[runtime-services] WARNING: testing 9681 with unverified private ABI; "
                + $"fingerprint={abi.Fingerprint}; verified=False. Native interface compatibility is not established.");
        }

        var session = new RuntimeServiceHost(
            abi: abi,
            writer: writer);

        if (Interlocked.CompareExchange(
                location1: ref _active,
                value: session,
                comparand: null) is not null)
        {
            throw new InvalidOperationException(message: "Local runtime services already own this process.");
        }

        session._trace.Write(
            operation: "Enabled",
            details: "localUser=True; persistentStorage=True; onlineIdentity=False; hostServiceAllowlist=True");

        return session;
    }

    internal nint? ResolveExport(
        nint module,
        byte* name,
        nint original)
    {
        if (original == 0
            || !RuntimeBridgeMemoryReader.TryReadAnsi(
                address: (nint)name,
                maxChars: 64,
                value: out var export)
            || export != "QueryApiImpl")
        {
            return null;
        }

        var path = RuntimeBridgeNativeMethods.GetModulePath(module: module);

        if (path is null || !RuntimeBridgeDiagnostics.IsRuntimeModule(path: path))
        {
            return null;
        }

        if (!_abi.CanBindLocalServices(
                modulePath: path,
                module: module,
                export: export,
                target: original))
        {
            _trace.Write(
                operation: "RuntimeBindingRejected",
                details: "reason=localServiceAbiOrExportMismatch");

            return 0;
        }

        lock (_bindingGate)
        {
            if (_query != 0 && (_query != original || _moduleReference != module))
            {
                _trace.Write(
                    operation: "RuntimeBindingRejected",
                    details: "reason=conflictingRuntimeAddress");

                return 0;
            }

            if (_query == 0)
            {
                if (GetModuleHandleExW(
                        flags: 4,
                        address: (char*)original,
                        module: out var ownedModule)
                    == 0)
                {
                    return 0;
                }

                // The service objects and their host async backend remain valid until process exit.
                _moduleReference = ownedModule;
                _query = original;
            }
        }

        return (nint)(delegate* unmanaged[Stdcall]<Guid*, Guid*, nint*, int>)&Query;
    }

    private LocalUserService CreateUsers()
    {
        var provider = RuntimeServiceRoutingPolicy.AsyncProvider;
        nint asyncObject = 0;

        var result = InvokeHost(
            provider: &provider,
            requested: &provider,
            output: &asyncObject);

        if (result < 0 || asyncObject == 0)
        {
            throw new InvalidOperationException(
                message: $"The runtime async service is unavailable (0x{unchecked((uint)result):X8}).");
        }

        // These identifiers belong only to the emulator's local profile, not an authenticated online account.
        var asyncService = new HostRuntimeAsyncService(interfaceObject: asyncObject);

        try
        {
            return new LocalUserService(
                asyncService: asyncService,
                profile: new LocalUserProfile(
                    LocalId: 1,
                    UserId: 0x4952580000000001,
                    Gamertag: "IraRationis"),
                trace: _trace);
        }
        catch
        {
            asyncService.Dispose();

            throw;
        }
    }

    private int InvokeHost(
        Guid* provider,
        Guid* requested,
        nint* output)
    {
        return ((delegate* unmanaged[Stdcall]<Guid*, Guid*, nint*, int>)_query)(
            provider,
            requested,
            output);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Query(
        Guid* provider,
        Guid* requested,
        nint* output)
    {
        var incoming = NativeErrorState.Capture();

        var call = RuntimeBridgeDiagnostics.BeginQuery(
            provider: (nint)provider,
            requestedInterface: (nint)requested,
            output: (nint)output);

        incoming.Restore();

        var result = RuntimeServiceResult.Failure;

        try
        {
            if (provider == null || requested == null || output == null)
            {
                result = RuntimeServiceResult.InvalidArgument;
            }
            else
            {
                *output = 0;

                result = Active!.ResolveService(
                    provider: provider,
                    requested: requested,
                    output: output);
            }
        }
        catch (Exception exception)
        {
            Active?._trace.Write(
                operation: "ServiceFailure",
                details: $"type={exception.GetType().Name}; hresult=0x80004005");
        }

        var outgoing = NativeErrorState.Capture();

        try
        {
            RuntimeBridgeDiagnostics.EndResult(
                call: call,
                result: result,
                error: outgoing.SystemError,
                output: (nint)output);

            return result;
        }
        finally
        {
            outgoing.Restore();
        }
    }

    private int ResolveService(
        Guid* provider,
        Guid* requested,
        nint* output)
    {
        if (*provider == LocalUserService.Provider)
        {
            return _users.Value.TryQuery(
                requested: *requested,
                address: out *output)
                ? RuntimeServiceResult.Success
                : RuntimeServiceResult.NoInterface;
        }

        if (*provider == PersistentLocalStorageService.ProviderId)
        {
            return _storage.Value.TryQuery(
                requestedInterface: *requested,
                address: out *output)
                ? RuntimeServiceResult.Success
                : RuntimeServiceResult.NoInterface;
        }

        if (*provider == TitleRuntimeService.Provider)
        {
            return _title.Value.TryQuery(
                requested: *requested,
                address: out *output)
                ? RuntimeServiceResult.Success
                : RuntimeServiceResult.NoInterface;
        }

        if (RuntimeServiceRoutingPolicy.AllowsHost(
                provider: *provider,
                requestedInterface: *requested))
        {
            return InvokeHost(
                provider: provider,
                requested: requested,
                output: output);
        }

        _trace.Write(
            operation: $"UnsupportedProvider:{*provider:D}",
            details: $"interface={*requested:D}; hresult=0x80004002; localHandlesQuarantined=True");

        return RuntimeServiceResult.NoInterface;
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetModuleHandleExW(
        uint flags,
        char* address,
        out nint module);
}
