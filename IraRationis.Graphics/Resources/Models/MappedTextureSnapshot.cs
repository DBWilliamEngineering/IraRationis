/*
 * @file MappedTextureSnapshot.cs
 * @description Binds texture snapshot reads to a mapping owner's validation scope.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources.Models;

public delegate MappedTextureSnapshotStatus MappedTextureSnapshot(ulong address, ulong bytes,
    ImmutableArray<Run> expected, bool allowUntracked, Func<bool> read,
    ReadOnlySpan<(ulong Address, ulong Bytes)> activeRanges, bool allowRetiredPrivate);
