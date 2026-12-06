// /*
//  * @file MappedBufferAuthority.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\MappedBufferAuthority.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file        MappedBufferAuthority.cs
 * @description Binds the HLE mapping lease and physical GPU reservation observer.
 * @date        2026-12-04
 */
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static Func<ulong, ulong, bool>? _registerMappedGpuReservation;

    private static Func<ulong, ulong, ImmutableArray<Run>, Action?, bool>? _useMappedBufferBacking;

    private static bool _mappedGpuReservationHistoryIncomplete;

    public static void ConfigureMappedBufferAuthority(
        Func<ulong, ulong, bool> register,
        Func<ulong, ulong, ImmutableArray<Run>, Action?, bool> use)
    {
        ArgumentNullException.ThrowIfNull(argument: register);
        ArgumentNullException.ThrowIfNull(argument: use);

        lock (GpuWritableBackingGate)
        {
            if (_registerMappedGpuReservation is not null)
            {
                throw new InvalidOperationException(message: "Mapped buffer authority is already configured.");
            }

            _registerMappedGpuReservation = register;
            _useMappedBufferBacking = use;
        }
    }

    // Called with GpuWritableBackingGate held. A missed reservation cannot be repaired by late setup.
    private static void ObserveMappedGpuReservation(
        ulong address,
        ulong bytes)
    {
        if (!_mappedGpuReservationHistoryIncomplete
            && (_registerMappedGpuReservation is not { } register
                || !register(
                    arg1: address,
                    arg2: bytes)))
        {
            _mappedGpuReservationHistoryIncomplete = true;
        }
    }

    private static bool TryUseMappedBufferAuthority(
        ulong address,
        ulong bytes,
        ImmutableArray<Run> runs,
        Action? publish = null)
    {
        return !_mappedGpuReservationHistoryIncomplete
            && _useMappedBufferBacking is { } use
            && use(
                arg1: address,
                arg2: bytes,
                arg3: runs,
                arg4: publish);
    }
}
