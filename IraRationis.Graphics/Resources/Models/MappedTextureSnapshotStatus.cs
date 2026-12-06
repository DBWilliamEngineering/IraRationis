// /*
//  * @file MappedTextureSnapshotStatus.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\MappedTextureSnapshotStatus.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::15:12:23
//  */

/*
 * @file MappedTextureSnapshotStatus.cs
 * @description Describes the outcome of a sampled texture CPU snapshot.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Graphics.Resources.Models;

public enum MappedTextureSnapshotStatus : byte
{
    Untracked,

    Available,

    Captured,

    MappingUnavailable,

    MappingChanged,

    HistoryIncomplete,

    LiveGpuReservation,

    HistoricalPhysicalOverlap,

    ReadFailed,

    PrivateBackingUnavailable,

    CapturedRetiredPrivate
}
