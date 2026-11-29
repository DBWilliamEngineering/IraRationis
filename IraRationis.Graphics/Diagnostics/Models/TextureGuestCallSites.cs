/*
 * @file TextureGuestCallSites.cs
 * @description Stores a bounded set of guest return addresses for texture backing diagnostics.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Runtime.CompilerServices;

namespace IraRationis.Graphics.Diagnostics.Models;

[InlineArray(Capacity)]
internal struct TextureGuestCallSites
{
    internal const int Capacity = 6;

    private uint _firstReturnRva;
}
