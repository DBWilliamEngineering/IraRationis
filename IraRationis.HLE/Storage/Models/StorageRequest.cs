// /*
//  * @file StorageRequest.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\Models\StorageRequest.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Storage.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 0x48)]
internal struct StorageRequest
{
    [FieldOffset(offset: 0)] public ulong Options;

    [FieldOffset(offset: 8)] public nint Destination;

    [FieldOffset(offset: 16)] public ushort DestinationPageOffset;

    [FieldOffset(offset: 24)] public uint DestinationSize;

    [FieldOffset(offset: 32)] public nint Source;

    [FieldOffset(offset: 40)] public ulong Offset;

    [FieldOffset(offset: 48)] public uint SourceSize;

    [FieldOffset(offset: 52)] public uint IntermediateSize;

    [FieldOffset(offset: 56)] public ulong Tag;

    [FieldOffset(offset: 64)] public nint Name;
}
