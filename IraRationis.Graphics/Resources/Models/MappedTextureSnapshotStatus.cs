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
