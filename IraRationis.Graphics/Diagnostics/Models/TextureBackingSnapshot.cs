/*
 * @file TextureBackingSnapshot.cs
 * @description Carries verified mapped texture bytes and the address and reason a snapshot stopped.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Collections.Immutable;
using MappedBackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Diagnostics.Models;

public readonly record struct TextureBackingSnapshot(
    ImmutableArray<MappedBackingRun> Runs,
    ulong VerifiedBytes,
    string? StopReason = null,
    ulong StopAddress = 0,
    ulong AllocationBase = 0,
    ulong RegionBase = 0,
    ulong RegionBytes = 0,
    uint State = 0,
    uint Protection = 0,
    uint RegionType = 0)
{
    public bool Complete
    {
        get
        {
            return !Runs.IsDefaultOrEmpty && StopReason is null;
        }
    }
}
