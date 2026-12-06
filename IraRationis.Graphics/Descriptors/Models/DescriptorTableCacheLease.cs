// /*
//  * @file DescriptorTableCacheLease.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorTableCacheLease.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal sealed class DescriptorTableCacheLease(
    int slotIndex,
    ComputeBufferTable table,
    bool requiresMaterialization)
{
    internal int SlotIndex
    {
        get;
    } = slotIndex;

    internal ComputeBufferTable Table
    {
        get;
    } = table;

    internal bool RequiresMaterialization
    {
        get;
    } = requiresMaterialization;

    internal int DescriptorOffset
    {
        get
        {
            return SlotIndex * DescriptorTableCache.DescriptorsPerTable;
        }
    }
}
