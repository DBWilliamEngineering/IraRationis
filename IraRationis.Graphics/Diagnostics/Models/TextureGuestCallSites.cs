// /*
//  * @file TextureGuestCallSites.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\TextureGuestCallSites.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file TextureGuestCallSites.cs
 * @description Stores a bounded set of guest return addresses for texture backing diagnostics.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Runtime.CompilerServices;

namespace IraRationis.Graphics.Diagnostics.Models;

[InlineArray(length: Capacity)]
internal struct TextureGuestCallSites
{
    internal const int Capacity = 6;

    private uint _firstReturnRva;
}
