// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Immutable;
using Run = (ulong SectionId, ulong ByteOffset, ulong ByteLength);

namespace IraRationis.Graphics.Resources;

internal sealed record PhysicalBackingEpochTicket(
    PhysicalBackingEpochIndex Owner,
    ImmutableArray<Run> Runs,
    ulong Bytes,
    ImmutableArray<(ulong Section, ulong Page, ulong Epoch)> Stamps);
