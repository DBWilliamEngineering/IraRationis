// /*
//  * @file ResidentPublicationPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\ResidentPublicationPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Commands;

/// <summary>Managed preparation of an atomic scalar publication; native SEH is the fault boundary.</summary>
internal static unsafe partial class ResidentPublicationPolicy
{
    private const ulong Valid = 1UL;

    private const ulong Bad = 1UL << 31;

    private const ulong ProtectionMask = 0x7FFUL;

    private const ulong ReadWrite = 4UL;

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "K32QueryWorkingSetEx"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int QueryWorkingSet(
        nint process,
        WorkingSetEntry* entry,
        uint bytes);

    [LibraryImport(
         libraryName: "irx-native",
         EntryPoint = "IrxTryStoreValidatedScalar"),
     DefaultDllImportSearchPaths(paths: DllImportSearchPath.ApplicationDirectory)]
    private static partial int Store(
        nuint address,
        ulong value,
        uint bytes);

    private static bool CanPublish(
        nuint address,
        uint bytes)
    {
        return bytes is 4 or 8 && address != 0 && address % bytes == 0 && address <= nuint.MaxValue - bytes;
    }

    private static bool IsOrdinaryResidentPage(
        ulong attributes)
    {
        return (attributes & Valid) != 0
            && (attributes & Bad) == 0
            && ((attributes >> 4) & ProtectionMask) == ReadWrite;
    }

    internal static bool TryPublish(
        nuint address,
        ulong value,
        uint bytes)
    {
        if (!CanPublish(
                address: address,
                bytes: bytes))
        {
            return false;
        }

        var entry = new WorkingSetEntry { Address = address };

        if (QueryWorkingSet(
                process: -1,
                entry: &entry,
                bytes: (uint)sizeof(WorkingSetEntry))
            == 0
            || !IsOrdinaryResidentPage(attributes: entry.Attributes))
        {
            return false;
        }

        // The query is only a fresh observation. The native store still validates shape and
        // catches mapping faults; never use a managed pointer write here.
        return Store(
                address: address,
                value: value,
                bytes: bytes)
            != 0;
    }

    internal static void VerifyContracts()
    {
        if (sizeof(WorkingSetEntry) != 2 * sizeof(nuint)
            || !IsOrdinaryResidentPage(attributes: 0x41)
            || IsOrdinaryResidentPage(attributes: 0x40)
            || IsOrdinaryResidentPage(attributes: 0x41 | Bad)
            || IsOrdinaryResidentPage(attributes: 0x21)
            || IsOrdinaryResidentPage(attributes: 0x1041)
            || !CanPublish(
                address: 0x1000,
                bytes: 8)
            || CanPublish(
                address: 0x1001,
                bytes: 4)
            || CanPublish(
                address: 0,
                bytes: 4)
            || CanPublish(
                address: 0x1000,
                bytes: 2)
            || CanPublish(
                address: nuint.MaxValue - 7,
                bytes: 8))
        {
            throw new InvalidOperationException(message: "IRX managed resident publication policy contract failed.");
        }

        var value = 0x1122334455667788UL;

        var accepted = TryPublish(
            address: (nuint)(&value),
            value: 0xAABBCCDD,
            bytes: 4);

        var expected = accepted
            ? 0x11223344AABBCCDDUL
            : 0x1122334455667788UL;

        if (value != expected
            || TryPublish(
                address: (nuint)(&value) + 1,
                value: 0,
                bytes: 4))
        {
            throw new InvalidOperationException(
                message: "IRX managed resident publication did not preserve scalar width.");
        }

        Console.WriteLine(
            value: $"[graphics-probe] IRX managed publication policy passed; resident write accepted={accepted}.");
    }

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct WorkingSetEntry
    {
        internal nuint Address;

        internal nuint Attributes;
    }
}
