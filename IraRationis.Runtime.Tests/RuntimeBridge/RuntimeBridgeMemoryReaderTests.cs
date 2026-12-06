// /*
//  * @file RuntimeBridgeMemoryReaderTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\RuntimeBridgeMemoryReaderTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Diagnostics;
using IraRationis.HLE.Runtime.Diagnostics.Models;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal static unsafe class RuntimeBridgeMemoryReaderTests
{
    private const uint ReadWrite = 0x04;

    private const uint NoAccess = 0x01;

    private const uint Guard = 0x100;

    internal static void Run()
    {
        Require(
            condition: Marshal.SizeOf<RuntimeBridgeMemoryInformation>() == 48
            && Marshal.OffsetOf<RuntimeBridgeMemoryInformation>(fieldName: nameof(RuntimeBridgeMemoryInformation.State))
            == 32
            && Marshal.OffsetOf<RuntimeBridgeMemoryInformation>(
                fieldName: nameof(RuntimeBridgeMemoryInformation.Protection))
            == 36,
            message: "The diagnostic memory query must match the Windows x64 MEMORY_BASIC_INFORMATION layout.");

        var pageSize = Environment.SystemPageSize;

        var allocation = RuntimeBridgeMemoryNativeMethods.VirtualAlloc(
            address: 0,
            size: (nuint)(pageSize * 2),
            allocationType: 0x3000,
            protection: ReadWrite);

        Require(
            condition: allocation != 0,
            message: "The authored reader fixture must allocate its own pages.");

        try
        {
            KnownGuardPagesRemainArmed(
                allocation: allocation,
                pageSize: pageSize);

            TerminatedStringsStopBeforeInaccessiblePages(
                allocation: allocation,
                pageSize: pageSize);

            ExactValuesRequireEveryCoveredPage(
                allocation: allocation,
                pageSize: pageSize);

            ReservedPagesAreRejected(
                allocation: allocation,
                pageSize: pageSize);
        }
        finally
        {
            Require(
                condition: RuntimeBridgeMemoryNativeMethods.VirtualFree(
                    address: allocation,
                    size: 0,
                    freeType: 0x8000)
                != 0,
                message: "The authored reader fixture must release its owned reservation.");
        }

        Console.WriteLine(value: "Owned-memory runtime bridge reader protection and boundary contracts passed.");
    }

    private static void KnownGuardPagesRemainArmed(
        nint allocation,
        int pageSize)
    {
        *(char*)allocation = '\0';

        Protect(
            address: allocation,
            bytes: pageSize,
            protection: ReadWrite | Guard);

        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        var success = RuntimeBridgeMemoryReader.TryReadUtf16(
            address: allocation,
            maxChars: 8,
            value: out var _);

        RequireUnchangedErrors();

        Require(
            condition: !success && Protection(address: allocation) == (ReadWrite | Guard),
            message: "Inspecting a UTF-16 string must not consume a known guard page.");

        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        success = RuntimeBridgeMemoryReader.TryReadAnsi(
            address: allocation,
            maxChars: 8,
            value: out var _);

        RequireUnchangedErrors();

        Require(
            condition: !success && Protection(address: allocation) == (ReadWrite | Guard),
            message: "Inspecting an ANSI string must not consume a known guard page.");

        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        success = RuntimeBridgeMemoryReader.TryReadGuid(
            address: allocation,
            value: out var _);

        RequireUnchangedErrors();

        Require(
            condition: !success && Protection(address: allocation) == (ReadWrite | Guard),
            message: "Inspecting a GUID must not consume a known guard page.");

        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        success = RuntimeBridgeMemoryReader.TryReadPointer(
            address: allocation,
            value: out var _);

        RequireUnchangedErrors();

        Require(
            condition: !success && Protection(address: allocation) == (ReadWrite | Guard),
            message: "Inspecting a pointer must not consume a known guard page.");

        Protect(
            address: allocation,
            bytes: pageSize,
            protection: ReadWrite);
    }

    private static void TerminatedStringsStopBeforeInaccessiblePages(
        nint allocation,
        int pageSize)
    {
        var secondPage = allocation + pageSize;
        var finalCharacters = allocation + pageSize - 2 * sizeof(char);
        *(char*)finalCharacters = 'Q';
        *(char*)(finalCharacters + sizeof(char)) = '\0';

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: NoAccess);

        AuthoredRuntimeBridgeTargets.SetIncomingErrors();

        var success = RuntimeBridgeMemoryReader.TryReadUtf16(
            address: finalCharacters,
            maxChars: 32,
            value: out var text);

        RequireUnchangedErrors();

        Require(
            condition: success && text == "Q" && Protection(address: secondPage) == NoAccess,
            message:
            "A UTF-16 terminator in the page's last two bytes must stop inspection before the inaccessible next page.");

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadUtf16(
                address: finalCharacters,
                maxChars: 1,
                value: out var _),
            message: "A character limit that excludes the terminator must not produce a successful string.");

        *(char*)(finalCharacters + sizeof(char)) = 'R';

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadUtf16(
                address: finalCharacters,
                maxChars: 32,
                value: out var _)
            && Protection(address: secondPage) == NoAccess,
            message: "An unterminated UTF-16 string must stop with failure at the inaccessible page.");

        var finalBytes = allocation + pageSize - 2;
        *(byte*)finalBytes = (byte)'S';
        *(byte*)(finalBytes + 1) = 0;

        Require(
            condition: RuntimeBridgeMemoryReader.TryReadAnsi(
                address: finalBytes,
                maxChars: 32,
                value: out text)
            && text == "S",
            message: "An ANSI terminator at the page edge must stop inspection before the inaccessible next page.");

        *(byte*)finalBytes = 0xFF;

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadAnsi(
                address: finalBytes,
                maxChars: 32,
                value: out var _),
            message: "Non-ASCII export bytes must remain unclassified instead of being decoded ambiguously.");

        foreach (var limit in new[] { 0, -1 })
        {
            Require(
                condition: !RuntimeBridgeMemoryReader.TryReadUtf16(
                    address: allocation,
                    maxChars: limit,
                    value: out var _)
                && !RuntimeBridgeMemoryReader.TryReadAnsi(
                    address: allocation,
                    maxChars: limit,
                    value: out var _),
                message: "An empty or negative string inspection limit must not read memory.");
        }

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: ReadWrite);
    }

    private static void ExactValuesRequireEveryCoveredPage(
        nint allocation,
        int pageSize)
    {
        var secondPage = allocation + pageSize;
        var identifierAddress = secondPage - 8;
        var identifier = new Guid(g: "442cdf37-5e23-44c2-bd4a-6f4e213b6b2d");

        Require(
            condition: identifier.TryWriteBytes(
                destination: new Span<byte>(
                    pointer: (void*)identifierAddress,
                    length: 16)),
            message: "The authored GUID must occupy the two owned pages.");

        Require(
            condition: RuntimeBridgeMemoryReader.TryReadGuid(
                address: identifierAddress,
                value: out var observed)
            && observed == identifier,
            message: "A GUID spanning two readable pages must be read exactly.");

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: NoAccess);

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadGuid(
                address: identifierAddress,
                value: out var _),
            message: "An exact GUID read must reject an inaccessible second page.");

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: ReadWrite | Guard);

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadGuid(
                address: identifierAddress,
                value: out var _)
            && Protection(address: secondPage) == (ReadWrite | Guard),
            message: "A GUID's second-page preflight must reject the guard without consuming it.");

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: ReadWrite);

        Require(
            condition: RuntimeBridgeMemoryReader.TryReadGuid(
                address: identifierAddress,
                value: out observed)
            && observed == identifier,
            message:
            "Reader permission checks must observe a subsequent protection change without caching the earlier rejection.");

        var pointerAddress = secondPage - sizeof(nint) / 2;
        var expectedPointer = unchecked((nint)0x123456789ABC);

        MemoryMarshal.Write(
            destination: new Span<byte>(
                pointer: (void*)pointerAddress,
                length: sizeof(nint)),
            value: in expectedPointer);

        Require(
            condition: RuntimeBridgeMemoryReader.TryReadPointer(
                address: pointerAddress,
                value: out var observedPointer)
            && observedPointer == expectedPointer,
            message: "An unaligned pointer spanning readable pages must be read exactly.");

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: ReadWrite | Guard);

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadPointer(
                address: pointerAddress,
                value: out var _)
            && Protection(address: secondPage) == (ReadWrite | Guard),
            message: "A pointer's second-page preflight must reject the guard without consuming it.");

        Protect(
            address: secondPage,
            bytes: pageSize,
            protection: ReadWrite);
    }

    private static void ReservedPagesAreRejected(
        nint allocation,
        int pageSize)
    {
        var secondPage = allocation + pageSize;

        Require(
            condition: RuntimeBridgeMemoryNativeMethods.VirtualFree(
                address: secondPage,
                size: (nuint)pageSize,
                freeType: 0x4000)
            != 0,
            message: "The fixture must decommit its second page while retaining reservation ownership.");

        Require(
            condition: !RuntimeBridgeMemoryReader.TryReadGuid(
                address: secondPage,
                value: out var _)
            && !RuntimeBridgeMemoryReader.TryReadPointer(
                address: secondPage,
                value: out var _)
            && !RuntimeBridgeMemoryReader.TryReadUtf16(
                address: secondPage,
                maxChars: 8,
                value: out var _)
            && !RuntimeBridgeMemoryReader.TryReadAnsi(
                address: secondPage,
                maxChars: 8,
                value: out var _),
            message: "Reserved, uncommitted memory must not be inspected.");

        RuntimeBridgeMemoryInformation information;

        Require(
            condition: RuntimeBridgeMemoryNativeMethods.VirtualQuery(
                address: secondPage,
                information: &information,
                size: (nuint)sizeof(RuntimeBridgeMemoryInformation))
            == (nuint)sizeof(RuntimeBridgeMemoryInformation)
            && information.State == 0x2000,
            message: "The rejected address must still belong to the fixture's reserved page.");
    }

    private static void Protect(
        nint address,
        int bytes,
        uint protection)
    {
        Require(
            condition: RuntimeBridgeMemoryNativeMethods.VirtualProtect(
                address: address,
                size: (nuint)bytes,
                protection: protection,
                previousProtection: out var _)
            != 0,
            message: "The authored fixture must set its requested page protection.");
    }

    private static uint Protection(
        nint address)
    {
        RuntimeBridgeMemoryInformation information;

        Require(
            condition: RuntimeBridgeMemoryNativeMethods.VirtualQuery(
                address: address,
                information: &information,
                size: (nuint)sizeof(RuntimeBridgeMemoryInformation))
            == (nuint)sizeof(RuntimeBridgeMemoryInformation),
            message: "The authored fixture must query its owned page protection.");

        return information.Protection;
    }

    private static void RequireUnchangedErrors()
    {
        var systemError = Marshal.GetLastSystemError();
        var invocationError = Marshal.GetLastPInvokeError();

        Require(
            condition: systemError == AuthoredRuntimeBridgeTargets.IncomingSystemError
            && invocationError == AuthoredRuntimeBridgeTargets.IncomingInvocationError,
            message: "Diagnostic pointer inspection must preserve both incoming error states.");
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
