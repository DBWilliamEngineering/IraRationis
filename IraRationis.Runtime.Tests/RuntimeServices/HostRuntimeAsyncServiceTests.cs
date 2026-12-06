// /*
//  * @file HostRuntimeAsyncServiceTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\HostRuntimeAsyncServiceTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.HLE.Runtime.Services.Async;
using IraRationis.HLE.Runtime.Services.Async.Models;

namespace IraRationis.Runtime.Tests.RuntimeServices;

internal static unsafe class HostRuntimeAsyncServiceTests
{
    internal static void Run()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Console.WriteLine(value: "Host runtime async ABI contracts require Windows x64; skipped.");

            return;
        }

        var originalErrors = NativeErrorState.Capture();

        try
        {
            StructuresMatchPublicLayouts();
            ConstructionRequiresCompleteInterface();
            CallsPreserveArgumentsResultsAndErrorState();
            DisposalDuringCallRetainsTheInterface();
            DisposalRejectsNewCalls();
        }
        finally
        {
            originalErrors.Restore();
        }

        Console.WriteLine(value: "Authored host async ABI, forwarding, and reference lifetime contracts passed.");
    }

    private static void StructuresMatchPublicLayouts()
    {
        Require(
            condition: sizeof(XAsyncBlock) == 56
            && Marshal.OffsetOf<XAsyncBlock>(fieldName: nameof(XAsyncBlock.Queue)) == 0
            && Marshal.OffsetOf<XAsyncBlock>(fieldName: nameof(XAsyncBlock.Context)) == 8
            && Marshal.OffsetOf<XAsyncBlock>(fieldName: nameof(XAsyncBlock.Callback)) == 16,
            message: "XAsyncBlock must retain its three pointer fields and 32 opaque reserved bytes.");

        Require(
            condition: sizeof(XAsyncProviderData) == 32
            && Marshal.OffsetOf<XAsyncProviderData>(fieldName: nameof(XAsyncProviderData.Async)) == 0
            && Marshal.OffsetOf<XAsyncProviderData>(fieldName: nameof(XAsyncProviderData.BufferSize)) == 8
            && Marshal.OffsetOf<XAsyncProviderData>(fieldName: nameof(XAsyncProviderData.Buffer)) == 16
            && Marshal.OffsetOf<XAsyncProviderData>(fieldName: nameof(XAsyncProviderData.Context)) == 24,
            message: "XAsyncProviderData must match the Windows x64 provider callback layout.");

        Require(
            condition: (uint)XAsyncOperation.Begin == 0
            && (uint)XAsyncOperation.DoWork == 1
            && (uint)XAsyncOperation.GetResult == 2
            && (uint)XAsyncOperation.Cancel == 3
            && (uint)XAsyncOperation.Cleanup == 4,
            message: "Async provider operation values must match the public contract.");
    }

    private static void ConstructionRequiresCompleteInterface()
    {
        var rejected = false;

        try
        {
            using var unexpected = new HostRuntimeAsyncService(interfaceObject: 0);
        }
        catch (ArgumentException)
        {
            rejected = true;
        }

        Require(
            condition: rejected,
            message: "A null runtime interface must be rejected.");

        foreach (var slot in new[] { 1, 2, 7, 9, 10, 11, 18 })
        {
            using var authored = new AuthoredHostRuntimeAsyncInterface();
            authored.RemoveMethod(slot: slot);
            rejected = false;

            try
            {
                using var unexpected = new HostRuntimeAsyncService(interfaceObject: authored.Address);
            }
            catch (ArgumentException)
            {
                rejected = true;
            }

            Require(
                condition: rejected && AuthoredHostRuntimeAsyncTargets.ReferenceCount == 1,
                message: "A failed construction must leave the supplied reference with the caller.");
        }
    }

    private static void CallsPreserveArgumentsResultsAndErrorState()
    {
        using var authored = new AuthoredHostRuntimeAsyncInterface();
        using var service = new HostRuntimeAsyncService(interfaceObject: authored.Address);

        var asyncBlock = new XAsyncBlock { Queue = 17, Context = 29, Callback = 43 };

        var originalBytes = new ReadOnlySpan<byte>(
            pointer: &asyncBlock,
            length: sizeof(XAsyncBlock)).ToArray();

        var context = unchecked((nint)0xFEDCBA9876543210UL);
        var identity = unchecked((nint)0x923456781234ABCDUL);
        var provider = unchecked((nint)0xABCDEF0198765432UL);
        var buffer = unchecked((nint)0xE1234567ABCD9012UL);
        var bufferSize = unchecked((nuint)0xFEDCBA9876543210UL);

        var identityName = stackalloc byte[] { (byte)'A', (byte)'d', (byte)'d', 0 };

        foreach (var expectedResult in new[] { 0, AuthoredHostRuntimeAsyncTargets.FailureResult })
        {
            AuthoredHostRuntimeAsyncTargets.Result = expectedResult;
            AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();

            var result = service.Begin(
                asyncBlock: &asyncBlock,
                context: context,
                identity: identity,
                identityName: identityName,
                providerCallback: provider);

            CheckErrors();

            Require(
                condition: result == expectedResult
                && AuthoredHostRuntimeAsyncTargets.Instance == authored.Address
                && AuthoredHostRuntimeAsyncTargets.AsyncBlock == (nint)(&asyncBlock)
                && AuthoredHostRuntimeAsyncTargets.Context == context
                && AuthoredHostRuntimeAsyncTargets.Identity == identity
                && AuthoredHostRuntimeAsyncTargets.IdentityName == (nint)identityName
                && AuthoredHostRuntimeAsyncTargets.ProviderCallback == provider,
                message: "Begin must forward the full pointer widths, self pointer, callback, and HRESULT unchanged.");

            AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();

            result = service.Schedule(
                asyncBlock: &asyncBlock,
                delayMilliseconds: uint.MaxValue);

            CheckErrors();

            Require(
                condition: result == expectedResult
                && AuthoredHostRuntimeAsyncTargets.DelayMilliseconds == uint.MaxValue,
                message: "Schedule must preserve the unsigned 32-bit delay and HRESULT.");

            AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();

            service.Complete(
                asyncBlock: &asyncBlock,
                result: expectedResult,
                requiredBufferSize: bufferSize);

            CheckErrors();

            Require(
                condition: AuthoredHostRuntimeAsyncTargets.CompletionResult == expectedResult
                && AuthoredHostRuntimeAsyncTargets.BufferSize == bufferSize,
                message: "Complete must preserve the signed HRESULT and native-width result size.");

            var used = (nuint)197;
            AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();

            result = service.GetResult(
                asyncBlock: &asyncBlock,
                identity: identity,
                bufferSize: bufferSize,
                buffer: buffer,
                bufferUsed: &used);

            CheckErrors();

            Require(
                condition: result == expectedResult
                && AuthoredHostRuntimeAsyncTargets.Identity == identity
                && AuthoredHostRuntimeAsyncTargets.BufferSize == bufferSize
                && AuthoredHostRuntimeAsyncTargets.Buffer == buffer
                && AuthoredHostRuntimeAsyncTargets.BufferUsed == (nint)(&used)
                && used
                == (expectedResult >= 0
                    ? bufferSize
                    : 197),
                message: "GetResult must preserve pointers, size, result, and output behavior on success and failure.");

            AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();

            result = service.SubmitCallback(
                queue: buffer,
                port: uint.MaxValue,
                context: context,
                callback: provider);

            CheckErrors();

            Require(
                condition: result == expectedResult
                && AuthoredHostRuntimeAsyncTargets.Queue == buffer
                && AuthoredHostRuntimeAsyncTargets.Port == uint.MaxValue
                && AuthoredHostRuntimeAsyncTargets.Context == context
                && AuthoredHostRuntimeAsyncTargets.QueueCallback == provider,
                message: "SubmitCallback must preserve the queue, unsigned port, context, callback, and HRESULT.");
        }

        Require(
            condition: new ReadOnlySpan<byte>(
                pointer: &asyncBlock,
                length: sizeof(XAsyncBlock)).SequenceEqual(other: originalBytes),
            message: "The adapter must never interpret or modify XAsyncBlock state.");

        Require(
            condition: AuthoredHostRuntimeAsyncTargets.TargetCalls == 10
            && AuthoredHostRuntimeAsyncTargets.AddReferenceCalls == 10
            && AuthoredHostRuntimeAsyncTargets.ReleaseReferenceCalls == 10
            && AuthoredHostRuntimeAsyncTargets.ReferenceCount == 1,
            message: "Every native call must own and release one temporary interface reference.");
    }

    private static void DisposalDuringCallRetainsTheInterface()
    {
        using var authored = new AuthoredHostRuntimeAsyncInterface();
        using var service = new HostRuntimeAsyncService(interfaceObject: authored.Address);
        var asyncBlock = new XAsyncBlock();
        AuthoredHostRuntimeAsyncTargets.DuringBegin = service.Dispose;

        var result = service.Begin(
            asyncBlock: &asyncBlock,
            context: 0,
            identity: 0,
            identityName: null,
            providerCallback: 0);

        Require(
            condition: result == 0
            && !AuthoredHostRuntimeAsyncTargets.CallbackFailed
            && AuthoredHostRuntimeAsyncTargets.ReferencesAfterCallback == 1
            && AuthoredHostRuntimeAsyncTargets.ReferenceCount == 0
            && AuthoredHostRuntimeAsyncTargets.ReleaseReferenceCalls == 2,
            message:
            "Disposal during a native call must release the session reference while retaining the in-flight call reference.");

        AuthoredHostRuntimeAsyncTargets.DuringBegin = null;
    }

    private static void DisposalRejectsNewCalls()
    {
        using var authored = new AuthoredHostRuntimeAsyncInterface();
        using var service = new HostRuntimeAsyncService(interfaceObject: authored.Address);
        AuthoredHostRuntimeAsyncTargets.SetIncomingErrors();
        service.Dispose();

        Require(
            condition: Marshal.GetLastSystemError() == AuthoredHostRuntimeAsyncTargets.IncomingSystemError
            && Marshal.GetLastPInvokeError() == AuthoredHostRuntimeAsyncTargets.IncomingPInvokeError,
            message: "Releasing the owned interface must preserve the caller's native error state.");

        service.Dispose();
        var rejected = false;

        try
        {
            service.Schedule(
                asyncBlock: null,
                delayMilliseconds: 0);
        }
        catch (ObjectDisposedException)
        {
            rejected = true;
        }

        Require(
            condition: rejected
            && AuthoredHostRuntimeAsyncTargets.ReferenceCount == 0
            && AuthoredHostRuntimeAsyncTargets.ReleaseReferenceCalls == 1
            && AuthoredHostRuntimeAsyncTargets.TargetCalls == 0,
            message: "Disposal must release ownership once and prevent subsequent native calls.");
    }

    private static void CheckErrors()
    {
        var systemError = Marshal.GetLastSystemError();
        var pinvokeError = Marshal.GetLastPInvokeError();

        Require(
            condition: AuthoredHostRuntimeAsyncTargets.ObservedSystemError
            == AuthoredHostRuntimeAsyncTargets.IncomingSystemError
            && AuthoredHostRuntimeAsyncTargets.ObservedPInvokeError
            == AuthoredHostRuntimeAsyncTargets.IncomingPInvokeError
            && systemError == AuthoredHostRuntimeAsyncTargets.OutgoingSystemError
            && pinvokeError == AuthoredHostRuntimeAsyncTargets.OutgoingPInvokeError,
            message: "Reference management must preserve both native error channels before and after the target call.");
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
