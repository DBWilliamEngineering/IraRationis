// /*
//  * @file MappedTextureSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\MappedTextureSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::16:12:38
//  */

/*
 * @file MappedTextureSnapshot.cs
 * @description Binds texture snapshot reads to a mapping owner's validation scope.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources.Models;

public delegate MappedTextureSnapshotStatus MappedTextureSnapshot(
    ulong address,
    ulong bytes,
    ImmutableArray<Run> expected,
    bool allowUntracked,
    Func<bool> read,
    ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges,
    bool allowRetiredPrivate);
