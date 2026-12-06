// /*
//  * @file TextureBackingEvent.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\Models\TextureBackingEvent.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::16:11:42
//  */

/*
 * @file TextureBackingEvent.cs
 * @description Captures a guest texture backing event without retaining the resource.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Collections.Immutable;
using IraRationis.Graphics.Resources.Models;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Diagnostics.Models;

internal readonly record struct TextureBackingEvent(
    string Operation,
    ulong Address,
    ulong Size,
    long Generation,
    ResourceDescription Description,
    nint WriterQueue,
    long Presents,
    TextureGuestCallSites GuestCallSites,
    ImmutableArray<MappedBackingRun> MappedBacking);
