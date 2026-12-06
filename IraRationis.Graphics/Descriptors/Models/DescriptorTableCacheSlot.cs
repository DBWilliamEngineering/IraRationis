// /*
//  * @file DescriptorTableCacheSlot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorTableCacheSlot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal sealed class DescriptorTableCacheSlot
{
    internal DescriptorTableCacheLease? Active;

    internal ulong Fence;

    internal bool Ready;

    internal ComputeBufferTable Table;
}
