// /*
//  * @file CpuShaderInputSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\CpuShaderInputSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file CpuShaderInputSnapshot.cs
 * @description Copies bounded shader inputs after proving the current CPU backing.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // The caller owns the guest synchronization contract. No GPU wait is performed here.
    // The reservation gate excludes new host reservations; mapped snapshots additionally hold
    // the HLE mapping lease for the synchronous copy. Private memory is a point-in-time read.
    private static bool TryReadCpuShaderInput(
        ulong address,
        Span<byte> destination,
        out string reason)
    {
        reason = string.Empty;
        var length = destination.Length;
        var bytes = (ulong)length;

        if (length == 0 || address == 0 || address > (ulong)nint.MaxValue || bytes > (ulong)nint.MaxValue - address)
        {
            reason = "invalid CPU shader input extent";

            return false;
        }

        lock (GpuWritableBackingGate)
        {
            if (_gpuWritableBackingHistoryIncomplete)
            {
                reason = "CPU shader input GPU reservation history is incomplete";

                return false;
            }

            var overlapsHistory = HasGpuWritableBackingOverlap(
                address: address,
                bytes: bytes);

            if (IsPrivateShaderInput(
                    address: address,
                    bytes: bytes))
            {
                if (overlapsHistory)
                {
                    return TryReadRetiredPrivateShaderInput(
                        address: address,
                        destination: destination,
                        reason: out reason);
                }

                if (TryReadGuestMemory(
                        address: address,
                        destination: destination))
                {
                    return true;
                }

                reason = "private CPU shader input unreadable";

                return false;
            }

            if (overlapsHistory)
            {
                reason = "non-private CPU shader input overlaps GPU reservation history";

                return false;
            }

            if (_describeTextureMappedBackingPair is not { } describe)
            {
                reason = "mapped shader input provider unavailable";

                return false;
            }

            (var source, var _) = describe(
                arg1: address,
                arg2: bytes,
                arg3: address,
                arg4: bytes);

            if (source.Status != MappedTransferBacking
                || !CoversBacking(
                    runs: source.Runs,
                    bytes: bytes))
            {
                reason = $"shader input backing status={source.Status}";

                return false;
            }

            // The existing mapped authority provider invokes its callback synchronously while
            // holding ViewGate. Never capture a Span in the closure or escape this fixed scope.
            var copied = false;

            fixed (byte* target = destination)
            {
                var pointer = (nint)target;

                if (!TryUseMappedBufferAuthority(
                        address: address,
                        bytes: bytes,
                        runs: source.Runs,
                        publish: () => copied = TryReadGuestMemory(
                            address: address,
                            destination: new Span<byte>(
                                pointer: (void*)pointer,
                                length: length))))
                {
                    reason = "mapped shader input identity or GPU exclusion refused";

                    return false;
                }
            }

            if (!copied)
            {
                reason = "mapped shader input unreadable";

                return false;
            }

            return true;
        }
    }

    private static bool TryReadRetiredPrivateShaderInput(
        ulong address,
        Span<byte> destination,
        out string reason)
    {
        if (_textureReservationHistoryIncomplete || _captureMappedTextureBacking is not { } capture)
        {
            reason = "retired private shader input reservation authority is unavailable";

            return false;
        }

        var length = destination.Length;
        var bytes = (ulong)length;
        MappedTextureSnapshotStatus status;

        fixed (byte* target = destination)
        {
            var pointer = (nint)target;

            status = capture(
                address: address,
                bytes: bytes,
                expected: default(ImmutableArray<(ulong SectionId, ulong ByteOffset, ulong ByteLength)>),
                allowUntracked: false,
                read: () => IsPrivateShaderInput(
                        address: address,
                        bytes: bytes)
                    && TryReadGuestMemory(
                        address: address,
                        destination: new Span<byte>(
                            pointer: (void*)pointer,
                            length: length)),
                activeRanges: default(ReadOnlySpan<(ulong Address, ulong Bytes)>),
                allowRetiredPrivate: true);
        }

        if (status == MappedTextureSnapshotStatus.CapturedRetiredPrivate)
        {
            reason = string.Empty;

            return true;
        }

        reason = $"private shader input status={status}; address=0x{address:X}; bytes={bytes}";

        return false;
    }

    private static bool IsPrivateShaderInput(
        ulong address,
        ulong bytes)
    {
        const uint memPrivate = 0x20000;
        const uint memCommit = 0x1000;
        const uint pageGuard = 0x100;
        var end = address + bytes;

        while (address < end)
        {
            var info = default(DescriptorMemoryInformation);

            if (QueryDescriptorMemory(
                    address: (nint)address,
                    information: &info,
                    length: (nuint)sizeof(DescriptorMemoryInformation))
                == 0
                || info.Type != memPrivate
                || info.State != memCommit
                || (info.Protect & pageGuard) != 0
                || (info.Protect & 0xff) is not (2 or 4 or 8 or 0x20 or 0x40 or 0x80))
            {
                return false;
            }

            var start = (ulong)info.BaseAddress;
            var size = (ulong)info.RegionSize;

            if (start > address || size > ulong.MaxValue - start || start + size <= address)
            {
                return false;
            }

            address = start + size;
        }

        return true;
    }
}
