// SPDX-License-Identifier: GPL-3.0-or-later
// Adapted from Zettrox/ztrx victory-hle/src/modules/xmem.rs.

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Memory.Models;

[StructLayout(LayoutKind.Explicit, Size = 48)]
internal struct XMemMemoryInformation
{
    [FieldOffset(0)] public nuint BaseAddress;
    [FieldOffset(8)] public nuint AllocationBase;
    [FieldOffset(24)] public nuint RegionSize;
    [FieldOffset(32)] public uint State;
    [FieldOffset(36)] public uint Protection;
    [FieldOffset(40)] public uint Type;
}
