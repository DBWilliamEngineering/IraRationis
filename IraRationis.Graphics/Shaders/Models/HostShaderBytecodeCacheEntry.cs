// /*
//  * @file HostShaderBytecodeCacheEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\HostShaderBytecodeCacheEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed class HostShaderBytecodeCacheEntry(
    (string Source, string Profile) key,
    Func<byte[]?> compile,
    long charge)
{
    internal readonly (string Source, string Profile) Key = key;

    internal readonly Lazy<byte[]?> Value = new(
        valueFactory: compile,
        mode: LazyThreadSafetyMode.ExecutionAndPublication);

    internal long Charge = charge;

    internal LinkedListNode<HostShaderBytecodeCacheEntry>? Node;

    internal byte[]? Result;
}
