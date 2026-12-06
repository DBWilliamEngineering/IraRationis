// /*
//  * @file MappedViewEntryComparer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\MappedViewEntryComparer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Memory.Models;

namespace IraRationis.HLE.Memory;

internal sealed class MappedViewEntryComparer<T> : IComparer<MappedViewEntry<T>>
    where T : class
{
    public static readonly MappedViewEntryComparer<T> Instance = new();

    public int Compare(
        MappedViewEntry<T> left,
        MappedViewEntry<T> right)
    {
        return left.Address.CompareTo(value: right.Address);
    }
}
