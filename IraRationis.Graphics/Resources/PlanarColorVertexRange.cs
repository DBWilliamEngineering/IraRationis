// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Graphics.Resources;

internal static class PlanarColorVertexRange
{
    internal const uint MaximumVertices = 65536;
    private const uint Stride = 24;

    internal static bool TryPlan(uint vertices, uint first, uint stride, ulong address, ulong available,
        int prefix, ulong used, ulong budget, out ulong source, out int bytes, out int capacity)
    {
        source = 0;
        bytes = 0;
        capacity = 0;
        var limit = (ulong)nint.MaxValue;
        if (vertices is < 3 or > MaximumVertices || stride != Stride || prefix < 0 ||
            address == 0 || address > limit || used > budget)
        {
            return false;
        }

        var offset = (ulong)first * stride;
        var size = (ulong)vertices * stride;
        var total = size + (uint)prefix;
        if (offset > available || size > available - offset || offset > limit - address ||
            size > limit - address - offset || total > int.MaxValue || total > budget - used)
        {
            return false;
        }

        source = address + offset;
        bytes = (int)size;
        capacity = (int)total;

        return true;
    }

    internal static void Verify()
    {
        const ulong address = 0x10000;
        const int prefix = 768;
        if (!TryPlan(6, 2, 24, address, 192, prefix, 0, 4096, out var source, out var bytes,
                out var capacity) || source != address + 48 || bytes != 144 || capacity != 912 ||
            !TryPlan(3, 0, 24, address, 72, prefix, 0, 840, out _, out _, out _) ||
            TryPlan(2, 0, 24, address, 72, prefix, 0, 4096, out _, out _, out _) ||
            TryPlan(MaximumVertices + 1, 0, 24, address, ulong.MaxValue, prefix, 0, ulong.MaxValue,
                out _, out _, out _) ||
            TryPlan(6, 2, 24, address, 191, prefix, 0, 4096, out _, out _, out _) ||
            TryPlan(6, 2, 24, address, 192, prefix, 4000, 4096, out _, out _, out _) ||
            TryPlan(6, 2, 24, address, 192, prefix, 1, 0, out _, out _, out _) ||
            TryPlan(3, uint.MaxValue, 24, (ulong)nint.MaxValue - 24, ulong.MaxValue, prefix, 0,
                ulong.MaxValue, out _, out _, out _) ||
            TryPlan(3, 0, 24, address, 72, int.MaxValue, 0, ulong.MaxValue, out _, out _, out _))
        {
            throw new InvalidOperationException("Planar-color strip vertex-range contract failed.");
        }

        Console.WriteLine("[graphics-probe] Planar-color bounded triangle-strip range contracts passed (CPU only).");
    }
}
