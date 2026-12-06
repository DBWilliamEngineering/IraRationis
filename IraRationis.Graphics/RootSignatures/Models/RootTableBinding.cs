// /*
//  * @file RootTableBinding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\RootSignatures\Models\RootTableBinding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.RootSignatures.Models;

internal readonly record struct RootTableBinding(
    uint Parameter,
    uint DescriptorIndex,
    uint RangeKind);
