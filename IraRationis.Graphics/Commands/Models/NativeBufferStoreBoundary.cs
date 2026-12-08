// /*
//  * @file NativeBufferStoreBoundary.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\NativeBufferStoreBoundary.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file NativeBufferStoreBoundary.cs
 * @description Retains a validated buffer view and the range written by an ordered native buffer store.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Collections.Immutable;
using IraRationis.Shaders.Compute.Models;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Commands.Models;

internal sealed record NativeBufferStoreBoundary(
    CpuBufferView Target,
    NativeBufferStorePlan Plan,
    int WordCount,
    string BackingKind,
    ImmutableArray<MappedBackingRun> Backing,
    uint StoreCount = 0,
    uint StrideWords = 0,
    IndirectDispatchSource? Indirect = null,
    uint InlineScalar = 0,
    uint GroupsX = 0,
    bool GpuCandidate = false);
