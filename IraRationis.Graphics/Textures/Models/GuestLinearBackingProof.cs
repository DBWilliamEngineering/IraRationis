/*
 * @file GuestLinearBackingProof.cs
 * @description Point-in-time identities for ordered CPU texture transfer endpoints.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Collections.Immutable;
using BackingRun = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Textures.Models;

internal readonly record struct GuestLinearBackingProof(
    ulong SourceAddress,
    ulong SourceBytes,
    string SourceKind,
    ImmutableArray<BackingRun> SourceRuns,
    ulong DestinationAddress,
    ulong DestinationBytes,
    string DestinationKind,
    ImmutableArray<BackingRun> DestinationRuns);
