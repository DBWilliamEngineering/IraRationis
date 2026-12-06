// /*
//  * @file WritableCacheLineProbeResult.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\Models\WritableCacheLineProbeResult.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Loader.Instructions.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public struct WritableCacheLineProbeResult
{
    public uint Size;

    public uint Cleared;

    public uint ResidentPageQueries;

    public uint ResidentPageHits;

    public uint RegionQueries;

    public uint AccessFaulted;

    public ulong ValidatedEnd;
}
