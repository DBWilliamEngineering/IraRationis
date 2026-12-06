// /*
//  * @file PlanarColorVertexRange.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\PlanarColorVertexRange.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Resources;

internal static class PlanarColorVertexRange
{
    internal const uint MaximumVertices = 65536;

    private const uint Stride = 24;

    internal static bool TryPlan(
        uint vertices,
        uint first,
        uint stride,
        ulong address,
        ulong available,
        int prefix,
        ulong used,
        ulong budget,
        out ulong source,
        out int bytes,
        out int capacity)
    {
        source = 0;
        bytes = 0;
        capacity = 0;
        var limit = (ulong)nint.MaxValue;

        if (vertices is < 3 or > MaximumVertices
            || stride != Stride
            || prefix < 0
            || address == 0
            || address > limit
            || used > budget)
        {
            return false;
        }

        var offset = (ulong)first * stride;
        var size = (ulong)vertices * stride;
        var total = size + (uint)prefix;

        if (offset > available
            || size > available - offset
            || offset > limit - address
            || size > limit - address - offset
            || total > int.MaxValue
            || total > budget - used)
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

        if (!TryPlan(
                vertices: 6,
                first: 2,
                stride: 24,
                address: address,
                available: 192,
                prefix: prefix,
                used: 0,
                budget: 4096,
                source: out var source,
                bytes: out var bytes,
                capacity: out var capacity)
            || source != address + 48
            || bytes != 144
            || capacity != 912
            || !TryPlan(
                vertices: 3,
                first: 0,
                stride: 24,
                address: address,
                available: 72,
                prefix: prefix,
                used: 0,
                budget: 840,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 2,
                first: 0,
                stride: 24,
                address: address,
                available: 72,
                prefix: prefix,
                used: 0,
                budget: 4096,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: MaximumVertices + 1,
                first: 0,
                stride: 24,
                address: address,
                available: ulong.MaxValue,
                prefix: prefix,
                used: 0,
                budget: ulong.MaxValue,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 6,
                first: 2,
                stride: 24,
                address: address,
                available: 191,
                prefix: prefix,
                used: 0,
                budget: 4096,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 6,
                first: 2,
                stride: 24,
                address: address,
                available: 192,
                prefix: prefix,
                used: 4000,
                budget: 4096,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 6,
                first: 2,
                stride: 24,
                address: address,
                available: 192,
                prefix: prefix,
                used: 1,
                budget: 0,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 3,
                first: uint.MaxValue,
                stride: 24,
                address: (ulong)nint.MaxValue - 24,
                available: ulong.MaxValue,
                prefix: prefix,
                used: 0,
                budget: ulong.MaxValue,
                source: out var _,
                bytes: out var _,
                capacity: out var _)
            || TryPlan(
                vertices: 3,
                first: 0,
                stride: 24,
                address: address,
                available: 72,
                prefix: int.MaxValue,
                used: 0,
                budget: ulong.MaxValue,
                source: out var _,
                bytes: out var _,
                capacity: out var _))
        {
            throw new InvalidOperationException(message: "Planar-color strip vertex-range contract failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Planar-color bounded triangle-strip range contracts passed (CPU only).");
    }
}
