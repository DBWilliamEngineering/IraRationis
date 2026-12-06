// /*
//  * @file DescriptorBindingCatalogResourceEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\DescriptorBindingCatalogResourceEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal sealed class DescriptorBindingCatalogResourceEntry(
    DescriptorResourceIdentity identity,
    ulong length,
    bool writable)
{
    internal readonly DescriptorResourceIdentity Identity = identity;

    internal readonly ulong Length = length;

    internal readonly bool Writable = writable;

    internal int Pins;
}
