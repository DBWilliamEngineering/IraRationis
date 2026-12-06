// /*
//  * @file StorageQueueDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\Models\StorageQueueDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Storage.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 0x20)]
internal struct StorageQueueDescription
{
    [FieldOffset(offset: 0)] public ulong SourceType;

    [FieldOffset(offset: 8)] public ushort Capacity;

    [FieldOffset(offset: 10)] public sbyte Priority;

    [FieldOffset(offset: 16)] public nint Name;

    [FieldOffset(offset: 24)] public ulong Options;
}
