// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Commands;

/// <summary>Managed preparation of an atomic scalar publication; native SEH is the fault boundary.</summary>
internal static unsafe partial class ResidentPublicationPolicy
{
    private const ulong Valid = 1UL;
    private const ulong Bad = 1UL << 31;
    private const ulong ProtectionMask = 0x7FFUL;
    private const ulong ReadWrite = 4UL;

    [LibraryImport("kernel32.dll", EntryPoint = "K32QueryWorkingSetEx")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int QueryWorkingSet(nint process, WorkingSetEntry* entry, uint bytes);

    [LibraryImport("irx-native", EntryPoint = "IrxTryStoreValidatedScalar")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory)]
    private static partial int Store(nuint address, ulong value, uint bytes);

    private static bool CanPublish(nuint address, uint bytes)
    {
        return bytes is 4 or 8 && address != 0 && address % bytes == 0 && address <= nuint.MaxValue - bytes;
    }

    private static bool IsOrdinaryResidentPage(ulong attributes)
    {
        return (attributes & Valid) != 0 && (attributes & Bad) == 0 &&
               ((attributes >> 4) & ProtectionMask) == ReadWrite;
    }

    internal static bool TryPublish(nuint address, ulong value, uint bytes)
    {
        if (!CanPublish(address, bytes))
        {
            return false;
        }

        var entry = new WorkingSetEntry { Address = address };

        if (QueryWorkingSet(-1, &entry, (uint)sizeof(WorkingSetEntry)) == 0 ||
            !IsOrdinaryResidentPage(entry.Attributes))
        {
            return false;
        }

        // The query is only a fresh observation. The native store still validates shape and
        // catches mapping faults; never use a managed pointer write here.
        return Store(address, value, bytes) != 0;
    }

    internal static void VerifyContracts()
    {
        if (sizeof(WorkingSetEntry) != 2 * sizeof(nuint) || !IsOrdinaryResidentPage(0x41) ||
            IsOrdinaryResidentPage(0x40) || IsOrdinaryResidentPage(0x41 | Bad) ||
            IsOrdinaryResidentPage(0x21) || IsOrdinaryResidentPage(0x1041) ||
            !CanPublish(0x1000, 8) || CanPublish(0x1001, 4) || CanPublish(0, 4) ||
            CanPublish(0x1000, 2) || CanPublish(nuint.MaxValue - 7, 8))
        {
            throw new InvalidOperationException("IRX managed resident publication policy contract failed.");
        }

        var value = 0x1122334455667788UL;
        var accepted = TryPublish((nuint)(&value), 0xAABBCCDD, 4);
        var expected = accepted ? 0x11223344AABBCCDDUL : 0x1122334455667788UL;

        if (value != expected || TryPublish((nuint)(&value) + 1, 0, 4))
        {
            throw new InvalidOperationException("IRX managed resident publication did not preserve scalar width.");
        }

        Console.WriteLine(
            $"[graphics-probe] IRX managed publication policy passed; resident write accepted={accepted}.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorkingSetEntry
    {
        internal nuint Address;
        internal nuint Attributes;
    }
}
