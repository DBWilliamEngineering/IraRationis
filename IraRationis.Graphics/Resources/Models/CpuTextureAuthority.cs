/*
 * @file CpuTextureAuthority.cs
 * @description Describes the virtual history check for CPU texture snapshots.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Graphics.Resources.Models;

internal enum CpuTextureAuthority : byte
{
    Available,
    InvalidExtent,
    HistoryIncomplete,
    HistoricalOverlap
}
