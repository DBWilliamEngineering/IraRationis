// /*
//  * @file NativePipelineCacheEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\NativePipelineCacheEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Drawing.Models;

internal sealed class NativePipelineCacheEntry<TKey, TValue>
    where TKey : class
    where TValue : class
{
    internal readonly (nint Device, TKey Metadata) Key;

    internal readonly TValue Value;

    internal NativePipelineCacheEntry(
        (nint Device, TKey Metadata) key,
        TValue value)
    {
        Key = key;

        Value = value;
    }
}
