// /*
//  * @file PersistentStorageSpaceInfo.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Storage\Models\PersistentStorageSpaceInfo.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Services.Storage.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct PersistentStorageSpaceInfo
{
    public ulong AvailableFreeBytes;

    public ulong TotalFreeBytes;

    public ulong UsedBytes;

    public ulong TotalBytes;
}
