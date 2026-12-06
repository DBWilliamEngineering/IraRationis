// /*
//  * @file CpuTextureAuthority.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\CpuTextureAuthority.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::15:12:43
//  */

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
