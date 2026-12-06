// /*
//  * @file InstructionMemoryProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Instructions\InstructionMemoryProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.ComponentModel;
using System.Runtime.InteropServices;
using IraRationis.Cli.Diagnostics.Instructions.Models;
using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Cli.Diagnostics.Instructions;

public static unsafe class InstructionMemoryProbe
{
    private const int CacheLineBytes = 64;

    private const byte Canary = 0xA5;

    public static void Run(
        TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(argument: output);

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException(message: "The instruction memory probe requires Windows x64.");
        }

        var pageSize = Environment.SystemPageSize;

        Require(
            condition: pageSize >= CacheLineBytes * 3 && pageSize % CacheLineBytes == 0,
            message: "The host page size must contain complete cache lines.");

        Require(
            condition: sizeof(WritableCacheLineProbeResult) == 32 && sizeof(InstructionProbeMemoryInformation) == 48,
            message: "The instruction memory probe ABI does not match Windows x64.");

        var nativeProbe = new NativeInstructionMemoryProbe();

        foreach (var residentPageQueries in new[] { false, true })
        {
            RunDemandZero(
                output: output,
                nativeProbe: nativeProbe,
                pageSize: pageSize,
                residentPageQueries: residentPageQueries);

            RunPrivateMemory(
                output: output,
                nativeProbe: nativeProbe,
                pageSize: pageSize,
                residentPageQueries: residentPageQueries);

            RunPageBoundary(
                output: output,
                nativeProbe: nativeProbe,
                pageSize: pageSize,
                residentPageQueries: residentPageQueries);

            RunUncommittedMemory(
                output: output,
                nativeProbe: nativeProbe,
                pageSize: pageSize,
                residentPageQueries: residentPageQueries);

            RunMappedMemory(
                output: output,
                nativeProbe: nativeProbe,
                pageSize: pageSize,
                residentPageQueries: residentPageQueries);
        }

        output.WriteLine(value: "Instruction memory validation contracts passed (authored allocations only).");
    }

    private static void RunDemandZero(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        int pageSize,
        bool residentPageQueries)
    {
        using var allocation = new InstructionProbeAllocation(size: (nuint)pageSize);

        var result = Probe(
            output: output,
            nativeProbe: nativeProbe,
            caseName: "demand-zero",
            address: allocation.Address,
            residentPageQueries: residentPageQueries);

        RequireCleared(
            result: result,
            address: allocation.Address);

        RequirePattern(
            bytes: Bytes(
                address: allocation.Address,
                length: pageSize),
            expected: 0,
            message: "Demand-zero allocation changed outside its zero state.");
    }

    private static void RunPrivateMemory(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        int pageSize,
        bool residentPageQueries)
    {
        using var allocation = new InstructionProbeAllocation(size: (nuint)pageSize);

        var page = Bytes(
            address: allocation.Address,
            length: pageSize);

        var target = allocation.Address + CacheLineBytes;

        if (residentPageQueries
            && InstructionProbeNativeMethods.VirtualLock(
                address: (nint)allocation.Address,
                size: (nuint)pageSize)
            == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot pin the positive resident-page probe fixture.");
        }

        try
        {
            page.Fill(value: Canary);

            var residentResult = Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "resident-private",
                address: target,
                residentPageQueries: residentPageQueries);

            RequireCleared(
                result: residentResult,
                address: target);

            RequireClearedLine(
                bytes: page,
                offset: CacheLineBytes);

            if (residentPageQueries)
            {
                Require(
                    condition: residentResult.ResidentPageQueries == 1
                    && residentResult.ResidentPageHits == 1
                    && residentResult.RegionQueries == 0
                    && residentResult.ValidatedEnd
                    == target + CacheLineBytes,
                    message: "A pinned RW page did not use the single-line working-set validation path.");
            }
            else
            {
                Require(
                    condition: residentResult.ResidentPageQueries == 0
                    && residentResult.ResidentPageHits == 0
                    && residentResult.RegionQueries == 1,
                    message: "Baseline validation must use one region query.");
            }
        }
        finally
        {
            if (residentPageQueries
                && InstructionProbeNativeMethods.VirtualUnlock(
                    address: (nint)allocation.Address,
                    size: (nuint)pageSize)
                == 0)
            {
                throw new Win32Exception(
                    error: Marshal.GetLastPInvokeError(),
                    message: "Cannot unpin the resident-page probe fixture.");
            }
        }

        page.Fill(value: Canary);

        RequireRejected(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "unaligned",
                address: target + 1,
                residentPageQueries: residentPageQueries),
            noQueries: true);

        RequireRejected(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "address-overflow",
                address: nuint.MaxValue - 63,
                residentPageQueries: residentPageQueries),
            noQueries: true);

        RequirePattern(
            bytes: page,
            expected: Canary,
            message: "Invalid addresses changed the allocation.");

        RunProtectionChanges(
            output: output,
            nativeProbe: nativeProbe,
            address: allocation.Address,
            pageSize: pageSize,
            residentPageQueries: residentPageQueries);
    }

    private static void RunProtectionChanges(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        nuint address,
        int pageSize,
        bool residentPageQueries)
    {
        foreach (var protection in new[]
                 {
                     InstructionProbeNativeMethods.ReadOnly,
                     InstructionProbeNativeMethods.NoAccess,
                     InstructionProbeNativeMethods.ReadWrite | InstructionProbeNativeMethods.Guard
                 })
        {
            Bytes(
                    address: address,
                    length: pageSize)
                .Fill(value: Canary);

            Protect(
                address: address,
                size: (nuint)pageSize,
                protection: protection);

            var caseName = protection switch
            {
                InstructionProbeNativeMethods.ReadOnly => "resident-then-readonly",
                InstructionProbeNativeMethods.NoAccess => "resident-then-noaccess",
                var _ => "resident-then-guard"
            };

            RequireRejected(
                result: Probe(
                    output: output,
                    nativeProbe: nativeProbe,
                    caseName: caseName,
                    address: address + CacheLineBytes,
                    residentPageQueries: residentPageQueries));

            Require(
                condition: Query(address: address)
                    .Protection
                == protection,
                message: "Validation changed the page protection or consumed its guard.");

            Protect(
                address: address,
                size: (nuint)pageSize,
                protection: InstructionProbeNativeMethods.ReadWrite);

            RequirePattern(
                bytes: Bytes(
                    address: address,
                    length: pageSize),
                expected: Canary,
                message: "Rejected validation changed protected memory.");
        }
    }

    private static void RunPageBoundary(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        int pageSize,
        bool residentPageQueries)
    {
        using var allocation = new InstructionProbeAllocation(size: (nuint)pageSize * 2);

        var firstPage = Bytes(
            address: allocation.Address,
            length: pageSize);

        var secondAddress = allocation.Address + (nuint)pageSize;

        firstPage.Fill(value: Canary);

        Bytes(
                address: secondAddress,
                length: pageSize)
            .Fill(value: Canary);

        Protect(
            address: secondAddress,
            size: (nuint)pageSize,
            protection: InstructionProbeNativeMethods.NoAccess);

        var lastLine = secondAddress - CacheLineBytes;

        RequireCleared(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "last-line-before-noaccess",
                address: lastLine,
                residentPageQueries: residentPageQueries),
            address: lastLine);

        RequireClearedLine(
            bytes: firstPage,
            offset: pageSize - CacheLineBytes);

        Require(
            condition: Query(address: secondAddress)
                .Protection
            == InstructionProbeNativeMethods.NoAccess,
            message: "A cache-line clear changed the neighboring inaccessible page protection.");

        Protect(
            address: secondAddress,
            size: (nuint)pageSize,
            protection: InstructionProbeNativeMethods.ReadWrite);

        RequirePattern(
            bytes: Bytes(
                address: secondAddress,
                length: pageSize),
            expected: Canary,
            message: "A cache-line clear crossed a page boundary.");
    }

    private static void RunUncommittedMemory(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        int pageSize,
        bool residentPageQueries)
    {
        using var allocation = new InstructionProbeAllocation(
            size: (nuint)pageSize,
            commit: false);

        var address = allocation.Address;

        RequireRejected(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "reserved",
                address: address,
                residentPageQueries: residentPageQueries));

        Commit(
            address: address,
            size: (nuint)pageSize);

        Bytes(
                address: address,
                length: pageSize)
            .Fill(value: Canary);

        if (InstructionProbeNativeMethods.VirtualFree(
                address: (nint)address,
                size: (nuint)pageSize,
                freeType: InstructionProbeNativeMethods.Decommit)
            == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot decommit instruction probe memory.");
        }

        RequireRejected(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "resident-then-decommitted",
                address: address,
                residentPageQueries: residentPageQueries));

        Commit(
            address: address,
            size: (nuint)pageSize);

        Bytes(
                address: address,
                length: pageSize)
            .Fill(value: Canary);

        RequireCleared(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "recommitted",
                address: address + CacheLineBytes,
                residentPageQueries: residentPageQueries),
            address: address + CacheLineBytes);

        RequireClearedLine(
            bytes: Bytes(
                address: address,
                length: pageSize),
            offset: CacheLineBytes);
    }

    private static void RunMappedMemory(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        int pageSize,
        bool residentPageQueries)
    {
        using var mapping = new InstructionProbeMapping(size: (nuint)pageSize);
        var firstAddress = mapping.Map(access: InstructionProbeNativeMethods.MapWrite);
        var aliasAddress = mapping.Map(access: InstructionProbeNativeMethods.MapWrite);
        var copyAddress = mapping.Map(access: InstructionProbeNativeMethods.MapCopy);

        var firstView = Bytes(
            address: firstAddress,
            length: pageSize);

        var aliasView = Bytes(
            address: aliasAddress,
            length: pageSize);

        var copyView = Bytes(
            address: copyAddress,
            length: pageSize);

        firstView.Fill(value: Canary);

        RequirePattern(
            bytes: aliasView,
            expected: Canary,
            message: "Mapped aliases do not share backing memory.");

        RequireCleared(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "mapped-alias",
                address: firstAddress + CacheLineBytes,
                residentPageQueries: residentPageQueries),
            address: firstAddress + CacheLineBytes);

        RequireClearedLine(
            bytes: firstView,
            offset: CacheLineBytes);

        RequireClearedLine(
            bytes: aliasView,
            offset: CacheLineBytes);

        firstView.Fill(value: Canary);

        Protect(
            address: firstAddress,
            size: (nuint)pageSize,
            protection: InstructionProbeNativeMethods.ReadOnly);

        RequireRejected(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "mapped-readonly",
                address: firstAddress + CacheLineBytes,
                residentPageQueries: residentPageQueries));

        RequirePattern(
            bytes: aliasView,
            expected: Canary,
            message: "Rejected mapped validation changed the shared backing memory.");

        Protect(
            address: firstAddress,
            size: (nuint)pageSize,
            protection: InstructionProbeNativeMethods.ReadWrite);

        RequirePattern(
            bytes: copyView,
            expected: Canary,
            message: "The fresh copy-on-write view differs from its source.");

        RequireCleared(
            result: Probe(
                output: output,
                nativeProbe: nativeProbe,
                caseName: "copy-on-write",
                address: copyAddress + CacheLineBytes,
                residentPageQueries: residentPageQueries),
            address: copyAddress + CacheLineBytes);

        RequireClearedLine(
            bytes: copyView,
            offset: CacheLineBytes);

        RequirePattern(
            bytes: firstView,
            expected: Canary,
            message: "Copy-on-write modified its source view.");

        RequirePattern(
            bytes: aliasView,
            expected: Canary,
            message: "Copy-on-write modified a shared alias.");
    }

    private static WritableCacheLineProbeResult Probe(
        TextWriter output,
        NativeInstructionMemoryProbe nativeProbe,
        string caseName,
        nuint address,
        bool residentPageQueries)
    {
        var result = nativeProbe.Clear(
            address: address,
            residentPageQueries: residentPageQueries);

        output.WriteLine(
            value:
            $"[instruction-memory] case={caseName}; residentPageQueries={residentPageQueries}; cleared={result.Cleared}; pageQueries={result.ResidentPageQueries}; pageHits={result.ResidentPageHits}; regionQueries={result.RegionQueries}; accessFaulted={result.AccessFaulted}; validatedEnd=0x{result.ValidatedEnd:X}.");

        Require(
            condition: result.Size == 32 && result.Cleared <= 1 && result.AccessFaulted <= 1,
            message: "The native instruction probe returned an invalid result.");

        Require(
            condition: residentPageQueries || result.ResidentPageQueries == 0,
            message: "Baseline validation unexpectedly queried the working set.");

        return result;
    }

    private static void RequireCleared(
        WritableCacheLineProbeResult result,
        nuint address)
    {
        Require(
            condition: result.Cleared == 1
            && result.AccessFaulted == 0
            && result.ValidatedEnd >= address + CacheLineBytes,
            message: "A writable cache line was not validated and cleared.");
    }

    private static void RequireRejected(
        WritableCacheLineProbeResult result,
        bool noQueries = false)
    {
        Require(
            condition: result.Cleared == 0 && result.AccessFaulted == 0,
            message: "Invalid memory reached the store instead of being rejected by validation.");

        if (noQueries)
        {
            Require(
                condition: result.ResidentPageQueries == 0 && result.ResidentPageHits == 0 && result.RegionQueries == 0,
                message: "Invalid cache-line arithmetic reached memory validation.");
        }
    }

    private static void RequireClearedLine(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        RequirePattern(
            bytes: bytes[..offset],
            expected: Canary,
            message: "Bytes preceding the cache line were modified.");

        RequirePattern(
            bytes: bytes.Slice(
                start: offset,
                length: CacheLineBytes),
            expected: 0,
            message: "The complete cache line was not cleared.");

        RequirePattern(
            bytes: bytes[(offset + CacheLineBytes)..],
            expected: Canary,
            message: "Bytes following the cache line were modified.");
    }

    private static void RequirePattern(
        ReadOnlySpan<byte> bytes,
        byte expected,
        string message)
    {
        // O(n) over authored probe buffers; never runs in the exception handler.
        foreach (var value in bytes)
        {
            Require(
                condition: value == expected,
                message: message);
        }
    }

    private static Span<byte> Bytes(
        nuint address,
        int length)
    {
        return new Span<byte>(
            pointer: (void*)address,
            length: length);
    }

    private static void Protect(
        nuint address,
        nuint size,
        uint protection)
    {
        var previousProtection = 0U;

        if (InstructionProbeNativeMethods.VirtualProtect(
                address: (nint)address,
                size: size,
                protection: protection,
                previousProtection: &previousProtection)
            == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot change instruction probe memory protection.");
        }
    }

    private static void Commit(
        nuint address,
        nuint size)
    {
        if (InstructionProbeNativeMethods.VirtualAlloc(
                address: (nint)address,
                size: size,
                allocationType: InstructionProbeNativeMethods.Commit,
                protection: InstructionProbeNativeMethods.ReadWrite)
            != (nint)address)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot commit instruction probe memory.");
        }
    }

    private static InstructionProbeMemoryInformation Query(
        nuint address)
    {
        var information = new InstructionProbeMemoryInformation();

        if (InstructionProbeNativeMethods.VirtualQuery(
                address: (nint)address,
                information: &information,
                size: (nuint)sizeof(InstructionProbeMemoryInformation))
            == 0)
        {
            throw new Win32Exception(
                error: Marshal.GetLastPInvokeError(),
                message: "Cannot inspect instruction probe memory.");
        }

        return information;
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
