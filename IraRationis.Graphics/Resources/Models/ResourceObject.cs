// /*
//  * @file ResourceObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\ResourceObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.Resources.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ResourceObject
{
    public GraphicsObjectHeader Header;

    public ResourceDescription Description;

    public GraphicsHeapProperties Properties;

    public uint HeapFlags;

    public ulong Address;

    public nint OwningHeap;

    public nint OwnedMemory;

    public long Generation;

    public nint FreeHook;

    public ulong AllocationAttributes;

    public nint HostResource;

    public ulong HostCharge;

    public nint HostWriterQueue;

    public ulong TracedBackingSize;

    public bool TracedTargetBinding;
}
