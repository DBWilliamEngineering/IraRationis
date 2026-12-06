// /*
//  * @file PhysicalBackingEpochTicket.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PhysicalBackingEpochTicket.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal sealed record PhysicalBackingEpochTicket(
    PhysicalBackingEpochIndex Owner,
    ImmutableArray<Run> Runs,
    ulong Bytes,
    ImmutableArray<(ulong Section, ulong Page, ulong Epoch)> Stamps);
