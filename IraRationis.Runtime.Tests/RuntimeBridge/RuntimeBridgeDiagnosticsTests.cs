// /*
//  * @file RuntimeBridgeDiagnosticsTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\RuntimeBridgeDiagnosticsTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.HLE.Runtime.Diagnostics.RuntimeBridgeCallbacks;
using IraRationis.PE.Models;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal static unsafe class RuntimeBridgeDiagnosticsTests
{
    private const ulong FirstVersion = 0xFEDCBA9876543210;

    private const ulong SecondVersion = 0x81234567ABCDEF01;

    private const ulong InitializationFlags = 0xCAFEFACE12345678;

    private const int FailureResult = unchecked((int)0x89240107);

    internal static void Run()
    {
        OptionsRequireExplicitEnablement();

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Console.WriteLine(value: "Runtime bridge unmanaged forwarding contracts require Windows x64; skipped.");

            return;
        }

        var originalErrors = NativeErrorState.Capture();

        try
        {
            SessionOwnershipIsExplicit();
            RuntimeBridgeAbiPolicyTests.Run();
            BindingPreservesUnknownAndConflictingTargets();
            InitializationPreservesFullWidthArguments();
            QueryPreservesPointersOutputsAndResults();
            LoaderCallsPreserveArgumentsAndOrdinals();
            WriterFailuresCannotChangeTargetCalls();
            DiagnosticLimitsDoNotSuppressTargetCalls();
            CachedCallbacksKeepForwardingAfterDisposal();
            RuntimeBridgeMemoryReaderTests.Run();
        }
        finally
        {
            originalErrors.Restore();
        }

        Console.WriteLine(value: "Authored runtime bridge forwarding, error-state, and lifetime contracts passed.");
    }

    private static void OptionsRequireExplicitEnablement()
    {
        Require(
            condition: RuntimeBridgeOptions.FromEnvironment(readVariable: _ => null) == new RuntimeBridgeOptions(),
            message: "Runtime bridge tracing must default to disabled.");

        foreach (var value in new[] { string.Empty, "0", "true", "01", "1 ", " 1" })
        {
            Require(
                condition: !RuntimeBridgeOptions.FromEnvironment(readVariable: _ => value)
                    .Enabled,
                message: "Runtime bridge tracing must require the exact environment value 1.");
        }

        Require(
            condition: RuntimeBridgeOptions.FromEnvironment(
                    readVariable: name => name == "IRX_RUNTIME_BRIDGE_TRACE"
                        ? "1"
                        : null)
                .Enabled,
            message: "The runtime bridge environment switch must enable the diagnostic explicitly.");

        using var writer = new DisruptiveRuntimeBridgeWriter(throwOnWrite: true);

        Require(
            condition: RuntimeBridgeDiagnostics.Begin(
                writer: writer,
                options: new RuntimeBridgeOptions()) is null
            && writer.Writes == 0,
            message: "Disabled diagnostics must neither create a session nor touch the diagnostic writer.");
    }

    private static void SessionOwnershipIsExplicit()
    {
        foreach (var limit in new[] { 0, -1, 4097 })
        {
            try
            {
                using var unexpected =
                    RuntimeBridgeDiagnostics.Begin(
                        writer: TextWriter.Null,
                        options: new RuntimeBridgeOptions(
                            Enabled: true,
                            PerOperationLimit: limit));

                throw new InvalidOperationException(message: "An invalid runtime bridge record limit was accepted.");
            }
            catch (ArgumentOutOfRangeException)
            {
            }
        }

        using var session = Begin(writer: TextWriter.Null);
        var rejected = false;

        try
        {
            using var duplicate = Begin(writer: TextWriter.Null);
        }
        catch (InvalidOperationException)
        {
            rejected = true;
        }

        Require(
            condition: rejected,
            message: "Concurrent diagnostic sessions must not replace the active session.");
    }

    private static void BindingPreservesUnknownAndConflictingTargets()
    {
        using var writer = new StringWriter();
        using var session = Begin(writer: writer);
        var original = (nuint)AuthoredRuntimeBridgeTargets.LoadLibraryAddress;

        var symbol = new ImportSymbol(
            Name: "LoadLibraryExW",
            HintOrOrdinal: 0);

        Require(
            condition: session.Observe(
                library: "unrelated.dll",
                symbol: symbol,
                address: original)
            == original,
            message: "An unrelated module's same-named function must remain untouched.");

        Require(
            condition: session.Observe(
                library: "kernel32.dll",
                symbol: new ImportSymbol(
                    Name: null,
                    HintOrOrdinal: 1),
                address: original)
            == original,
            message: "An ordinal host import must remain untouched.");

        Require(
            condition: session.Observe(
                library: "kernel32.dll",
                symbol: new ImportSymbol(
                    Name: "UnobservedExport",
                    HintOrOrdinal: 0),
                address: original)
            == original,
            message: "An unobserved host export must remain untouched.");

        Require(
            condition: session.Observe(
                library: "kernel32.dll",
                symbol: symbol,
                address: 0)
            == 0,
            message: "A failed host resolution must remain a null address.");

        var observed = session.Observe(
            library: "kernel32.dll",
            symbol: symbol,
            address: original);

        Require(
            condition: observed != original && observed != 0,
            message: "An enabled loader diagnostic must return its forwarding callback.");

        Require(
            condition: session.Observe(
                library: "API-MS-WIN-CORE-LIBRARYLOADER-L1-2-0.DLL",
                symbol: symbol,
                address: original)
            == observed,
            message: "An API-set alias for the same target must reuse the forwarding callback.");

        Require(
            condition: session.Observe(
                library: "kernelbase.dll",
                symbol: symbol,
                address: observed)
            == observed,
            message: "A previously wrapped pointer must not be wrapped recursively.");

        var conflicting = (nuint)AuthoredRuntimeBridgeTargets.AlternateLoadLibraryAddress;

        Require(
            condition: session.Observe(
                library: "kernelbase.dll",
                symbol: symbol,
                address: conflicting)
            == conflicting,
            message: "A conflicting alias target must be returned unchanged instead of retargeting cached callbacks.");

        Require(
            condition: session.Observe(
                library: "kernel32.dll",
                symbol: symbol,
                address: original)
            == observed,
            message: "A conflicting alias must not displace the original binding.");

        foreach (var name in new[] { "XErrorReport", "UninitializeApiImpl", "XUserAddAsync", "initializeapiimpl" })
        {
            Require(
                condition: RuntimeBridgeCallbacks.ObserveRuntimeExport(
                    name: name,
                    target: AuthoredRuntimeBridgeTargets.InitializeAddress)
                == AuthoredRuntimeBridgeTargets.InitializeAddress,
                message: "Unknown runtime exports and case mismatches must retain their exact address.");
        }

        Require(
            condition: RuntimeBridgeCallbacks.ObserveRuntimeExport(
                name: "QueryApiImpl",
                target: 0)
            == 0,
            message: "A missing runtime export must remain missing.");
    }

    private static void InitializationPreservesFullWidthArguments()
    {
        using var writer = new StringWriter();
        using var session = Begin(writer: writer);

        var initialize = (delegate* unmanaged[Stdcall]<ulong, ulong, int>)RuntimeBridgeCallbacks.ObserveRuntimeExport(
            name: "InitializeApiImpl",
            target: AuthoredRuntimeBridgeTargets.InitializeAddress);

        var initializeExtended =
            (delegate* unmanaged[Stdcall]<ulong, ulong, ulong, int>)RuntimeBridgeCallbacks.ObserveRuntimeExport(
                name: "InitializeApiImplEx",
                target: AuthoredRuntimeBridgeTargets.InitializeExtendedAddress);

        var initializeWithOptions =
            (delegate* unmanaged[Stdcall]<ulong, ulong, ulong, nint, int>)RuntimeBridgeCallbacks.ObserveRuntimeExport(
                name: "InitializeApiImplEx2",
                target: AuthoredRuntimeBridgeTargets.InitializeWithOptionsAddress);

        foreach (var expectedResult in new[] { 0, 1, FailureResult })
        {
            AuthoredRuntimeBridgeTargets.Configure(result: expectedResult);
            AuthoredRuntimeBridgeTargets.SetIncomingErrors();

            var result = initialize(
                FirstVersion,
                SecondVersion);

            RequireTargetErrors();

            Require(
                condition: result == expectedResult
                && AuthoredRuntimeBridgeTargets.FirstVersion == FirstVersion
                && AuthoredRuntimeBridgeTargets.SecondVersion == SecondVersion,
                message: "InitializeApiImpl must forward both complete version values and the exact HRESULT.");

            AuthoredRuntimeBridgeTargets.Configure(result: expectedResult);
            AuthoredRuntimeBridgeTargets.SetIncomingErrors();

            result = initializeExtended(
                FirstVersion,
                SecondVersion,
                InitializationFlags);

            RequireTargetErrors();

            Require(
                condition: result == expectedResult
                && AuthoredRuntimeBridgeTargets.FirstVersion == FirstVersion
                && AuthoredRuntimeBridgeTargets.SecondVersion == SecondVersion
                && AuthoredRuntimeBridgeTargets.Flags == InitializationFlags,
                message: "InitializeApiImplEx must preserve all 64 bits of each argument.");

            AuthoredRuntimeBridgeTargets.Configure(result: expectedResult);
            AuthoredRuntimeBridgeTargets.SetIncomingErrors();

            result = initializeWithOptions(
                FirstVersion,
                SecondVersion,
                InitializationFlags,
                1);

            RequireTargetErrors();

            Require(
                condition: result == expectedResult
                && AuthoredRuntimeBridgeTargets.FirstVersion == FirstVersion
                && AuthoredRuntimeBridgeTargets.SecondVersion == SecondVersion
                && AuthoredRuntimeBridgeTargets.Flags == InitializationFlags
                && AuthoredRuntimeBridgeTargets.Options == 1,
                message:
                "InitializeApiImplEx2 must preserve its full-width arguments and forward an opaque, unreadable options pointer.");
        }

        Require(
            condition: writer
                .ToString()
                .Contains(
                    value: "version1=0xFEDCBA9876543210",
                    comparisonType: StringComparison.Ordinal)
            && writer
                .ToString()
                .Contains(
                    value: "flags=0xCAFEFACE12345678",
                    comparisonType: StringComparison.Ordinal),
            message: "Initialization records must retain full-width argument evidence.");
    }

    private static void QueryPreservesPointersOutputsAndResults()
    {
        using var writer = new StringWriter();
        using var session = Begin(writer: writer);
        var query = QueryCallback();
        var provider = new Guid(g: "daf2c6c2-76ce-4c33-a6d0-c4498ed73762");
        var requestedInterface = new Guid(g: "641faed9-0552-47cf-8c0d-f679b55d90ab");
        var expectedObject = unchecked((nint)0x123456789ABC);

        foreach (var expectedResult in new[] { 0, 1, FailureResult })
        {
            nint output = 0x1234;

            AuthoredRuntimeBridgeTargets.Configure(
                result: expectedResult,
                pointerResult: expectedObject,
                writeOutput: expectedResult >= 0);

            AuthoredRuntimeBridgeTargets.SetIncomingErrors();

            var result = query(
                (nint)(&provider),
                (nint)(&requestedInterface),
                (nint)(&output));

            RequireTargetErrors();

            Require(
                condition: result == expectedResult
                && AuthoredRuntimeBridgeTargets.Provider == (nint)(&provider)
                && AuthoredRuntimeBridgeTargets.RequestedInterface
                == (nint)(&requestedInterface)
                && AuthoredRuntimeBridgeTargets.Output == (nint)(&output),
                message: "QueryApiImpl must forward the original three pointer arguments and exact HRESULT.");

            Require(
                condition: output
                == (expectedResult >= 0
                    ? expectedObject
                    : 0x1234),
                message:
                "QueryApiImpl must preserve the target's output and must not initialize a failed query's untouched output.");
        }

        AuthoredRuntimeBridgeTargets.Configure(result: FailureResult);
        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        var nullResult = query(
            0,
            0,
            0);

        RequireTargetErrors();

        Require(
            condition: nullResult == FailureResult
            && AuthoredRuntimeBridgeTargets.Provider == 0
            && AuthoredRuntimeBridgeTargets.RequestedInterface == 0
            && AuthoredRuntimeBridgeTargets.Output == 0,
            message: "Null query pointers must reach the target unchanged for its own validation.");

        Require(
            condition: provider == new Guid(g: "daf2c6c2-76ce-4c33-a6d0-c4498ed73762")
            && requestedInterface == new Guid(g: "641faed9-0552-47cf-8c0d-f679b55d90ab"),
            message: "Diagnostic GUID reads must not modify the caller's identifiers.");

        Require(
            condition: writer
                .ToString()
                .Contains(
                    value: provider.ToString(format: "D"),
                    comparisonType: StringComparison.Ordinal)
            && writer
                .ToString()
                .Contains(
                    value: requestedInterface.ToString(format: "D"),
                    comparisonType: StringComparison.Ordinal)
            && writer
                .ToString()
                .Contains(
                    value: "returnedObject=0x123456789ABC",
                    comparisonType: StringComparison.Ordinal),
            message: "Query records must identify readable GUIDs and the successful raw returned object.");
    }

    private static void LoaderCallsPreserveArgumentsAndOrdinals()
    {
        using var writer = new StringWriter();
        using var session = Begin(writer: writer);

        var load = (delegate* unmanaged[Stdcall]<char*, nint, uint, nint>)session.Observe(
            library: "kernel32.dll",
            symbol: new ImportSymbol(
                Name: "LoadLibraryExW",
                HintOrOrdinal: 0),
            address: (nuint)AuthoredRuntimeBridgeTargets.LoadLibraryAddress);

        var lookup = (delegate* unmanaged[Stdcall]<nint, byte*, nint>)session.Observe(
            library: "kernel32.dll",
            symbol: new ImportSymbol(
                Name: "GetProcAddress",
                HintOrOrdinal: 0),
            address: (nuint)AuthoredRuntimeBridgeTargets.LookupAddress);

        const uint flags = 0xFEDC0123;
        var file = unchecked((nint)0x123456789ABC);

        fixed (char* name = "C:\\authored\\XGameRuntime.dll")
        {
            foreach (var expectedModule in new nint[] { 0, 0x12345678 })
            {
                AuthoredRuntimeBridgeTargets.Configure(pointerResult: expectedModule);
                AuthoredRuntimeBridgeTargets.SetIncomingErrors();

                var result = load(
                    name,
                    file,
                    flags);

                RequireTargetErrors();

                Require(
                    condition: result == expectedModule
                    && AuthoredRuntimeBridgeTargets.Name == (nint)name
                    && AuthoredRuntimeBridgeTargets.File == file
                    && AuthoredRuntimeBridgeTargets.Flags == flags,
                    message:
                    "LoadLibraryExW must forward name, file, flags, and both success and failure results without loading a real runtime.");
            }
        }

        foreach (var ordinal in new[] { 0, 1, ushort.MaxValue })
        {
            AuthoredRuntimeBridgeTargets.Configure(pointerResult: 0x12345678);
            AuthoredRuntimeBridgeTargets.SetIncomingErrors();

            var result = lookup(
                0,
                (byte*)ordinal);

            RequireTargetErrors();

            Require(
                condition: result == 0x12345678
                && AuthoredRuntimeBridgeTargets.Module == 0
                && AuthoredRuntimeBridgeTargets.Name == ordinal,
                message:
                "GetProcAddress must forward ordinal pointers without reading them as strings or replacing the result.");
        }
    }

    private static void WriterFailuresCannotChangeTargetCalls()
    {
        foreach (var throwOnWrite in new[] { false, true })
        {
            foreach (var queryOperation in new[] { false, true })
            {
                using var writer = new DisruptiveRuntimeBridgeWriter(throwOnWrite: false);
                using var session = Begin(writer: writer);

                var callback = queryOperation
                    ? RuntimeBridgeCallbacks.ObserveRuntimeExport(
                        name: "QueryApiImpl",
                        target: AuthoredRuntimeBridgeTargets.QueryAddress)
                    : RuntimeBridgeCallbacks.ObserveRuntimeExport(
                        name: "InitializeApiImplEx2",
                        target: AuthoredRuntimeBridgeTargets.InitializeWithOptionsAddress);

                writer.ThrowOnWrite = throwOnWrite;
                var previousWrites = writer.Writes;
                AuthoredRuntimeBridgeTargets.Configure(result: FailureResult);
                AuthoredRuntimeBridgeTargets.SetIncomingErrors();

                var result = queryOperation
                    ? ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)callback)(
                        0,
                        0,
                        0)
                    : ((delegate* unmanaged[Stdcall]<ulong, ulong, ulong, nint, int>)callback)(
                        FirstVersion,
                        SecondVersion,
                        InitializationFlags,
                        1);

                RequireTargetErrors();

                Require(
                    condition: result == FailureResult && writer.Writes == previousWrites + 2,
                    message:
                    "Mutating or throwing diagnostic writers must not alter target invocation, HRESULT, or either error state.");
            }
        }
    }

    private static void DiagnosticLimitsDoNotSuppressTargetCalls()
    {
        using var writer = new StringWriter();

        using var session = RuntimeBridgeDiagnostics.Begin(
                writer: writer,
                options: new RuntimeBridgeOptions(
                    Enabled: true,
                    PerOperationLimit: 2))
            ?? throw new InvalidOperationException(message: "Enabled authored bridge session was not created.");

        var initialize = (delegate* unmanaged[Stdcall]<ulong, ulong, int>)RuntimeBridgeCallbacks.ObserveRuntimeExport(
            name: "InitializeApiImpl",
            target: AuthoredRuntimeBridgeTargets.InitializeAddress);

        AuthoredRuntimeBridgeTargets.Configure();

        for (var callIndex = 0; callIndex < 40; callIndex++)
        {
            _ = initialize(
                FirstVersion,
                SecondVersion);
        }

        session.Dispose();

        var records = writer
            .ToString()
            .Split(
                separator: Environment.NewLine,
                options: StringSplitOptions.RemoveEmptyEntries);

        Require(
            condition: AuthoredRuntimeBridgeTargets.Calls == 40
            && records.Count(
                predicate: record =>
                    record.Contains(
                        value: "phase=begin operation=Initialize ",
                        comparisonType: StringComparison.Ordinal))
            == 2
            && records.Count(
                predicate: record => record.Contains(
                    value: "phase=end operation=Initialize ",
                    comparisonType: StringComparison.Ordinal))
            == 2
            && records.Any(
                predicate: record =>
                    record.Contains(
                        value: "phase=summary operation=Initialize ",
                        comparisonType: StringComparison.Ordinal)
                    && record.Contains(
                        value: "started=40 completed=40 callsBeyondLimit=38",
                        comparisonType: StringComparison.Ordinal)),
            message:
            "A diagnostic record limit must bound output while every target call and completion remains counted.");
    }

    private static void CachedCallbacksKeepForwardingAfterDisposal()
    {
        using var writer = new StringWriter();
        using var session = Begin(writer: writer);

        var callback =
            RuntimeBridgeCallbacks.ObserveRuntimeExport(
                name: "InitializeApiImpl",
                target: AuthoredRuntimeBridgeTargets.InitializeAddress);

        session.Dispose();
        var recordsAfterDisposal = writer.ToString();

        AuthoredRuntimeBridgeTargets.Configure(result: FailureResult);
        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        var result = ((delegate* unmanaged[Stdcall]<ulong, ulong, int>)callback)(
            FirstVersion,
            SecondVersion);

        RequireTargetErrors();
        session.Dispose();

        Require(
            condition: result == FailureResult && writer.ToString() == recordsAfterDisposal,
            message:
            "Cached callbacks must retain their original target after disposal without emitting further diagnostic records.");

        Require(
            condition: session.Observe(
                library: "kernel32.dll",
                symbol: new ImportSymbol(
                    Name: "LoadLibraryExW",
                    HintOrOrdinal: 0),
                address: (nuint)AuthoredRuntimeBridgeTargets.LoadLibraryAddress)
            == (nuint)AuthoredRuntimeBridgeTargets.LoadLibraryAddress,
            message: "A disposed observer must stop creating or returning diagnostic bindings.");
    }

    private static delegate* unmanaged[Stdcall]<nint, nint, nint, int> QueryCallback()
    {
        return (delegate* unmanaged[Stdcall]<nint, nint, nint, int>)RuntimeBridgeCallbacks.ObserveRuntimeExport(
            name: "QueryApiImpl",
            target: AuthoredRuntimeBridgeTargets.QueryAddress);
    }

    private static RuntimeBridgeDiagnostics Begin(
        TextWriter writer)
    {
        return RuntimeBridgeDiagnostics.Begin(
                writer: writer,
                options: new RuntimeBridgeOptions(Enabled: true))
            ?? throw new InvalidOperationException(message: "Enabled authored bridge session was not created.");
    }

    private static void RequireTargetErrors()
    {
        var systemError = Marshal.GetLastSystemError();
        var invocationError = Marshal.GetLastPInvokeError();

        Require(
            condition: systemError == AuthoredRuntimeBridgeTargets.OutgoingSystemError
            && invocationError == AuthoredRuntimeBridgeTargets.OutgoingInvocationError,
            message: "The observer must preserve the target's native and managed outgoing error states.");

        Require(
            condition: AuthoredRuntimeBridgeTargets.Calls == 1
            && AuthoredRuntimeBridgeTargets.ObservedSystemError == AuthoredRuntimeBridgeTargets.IncomingSystemError
            && AuthoredRuntimeBridgeTargets.ObservedInvocationError
            == AuthoredRuntimeBridgeTargets.IncomingInvocationError,
            message: "The observer must call the target exactly once with both incoming error states intact.");
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
