// /*
//  * @file VirtualPageTable.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Memory\VirtualMemory\VirtualPageTable.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Memory.VirtualMemory.Models;

namespace IraRationis.Memory.VirtualMemory;

/// <summary>Software translation metadata. This does not change CPU or GPU hardware page tables.</summary>
public sealed class VirtualPageTable
{
    public const ulong PageSize = 65536;

    private readonly Lock _gate = new();

    private readonly Dictionary<ulong, MemoryPage> _pages = [];

    public void Map(
        ulong guestBase,
        nuint cpuBase,
        ulong gpuBase,
        ulong bytes,
        MemoryResidency residency)
    {
        if (guestBase % PageSize != 0 || bytes == 0 || bytes % PageSize != 0 || cpuBase == 0 || gpuBase == 0)
        {
            throw new ArgumentException(
                message: "Expected nonempty, page-aligned guest range and valid host mappings.");
        }

        _ = checked(guestBase + bytes - 1);

        _ = checked(cpuBase + (nuint)(bytes - 1));

        _ = checked(gpuBase + bytes - 1);

        lock (_gate)
        {
            for (var offset = 0UL; offset < bytes; offset += PageSize)
            {
                if (_pages.ContainsKey(key: (guestBase + offset) / PageSize))
                {
                    throw new InvalidOperationException(message: "Guest range overlaps an existing mapping.");
                }
            }

            for (var offset = 0UL; offset < bytes; offset += PageSize)
            {
                _pages.Add(
                    key: (guestBase + offset) / PageSize,
                    value: new MemoryPage(
                        CpuAddress: cpuBase + (nuint)offset,
                        GpuAddress: gpuBase + offset,
                        Residency: residency));
            }
        }
    }

    public bool TryTranslate(
        ulong guestAddress,
        out MemoryPage page)
    {
        lock (_gate)
        {
            if (!_pages.TryGetValue(
                    key: guestAddress / PageSize,
                    value: out var entry))
            {
                page = default(MemoryPage);

                return false;
            }

            var offset = guestAddress % PageSize;

            page = new MemoryPage(
                CpuAddress: entry.CpuAddress + (nuint)offset,
                GpuAddress: entry.GpuAddress + offset,
                Residency: entry.Residency);

            return true;
        }
    }

    public void Unmap(
        ulong guestBase,
        ulong bytes)
    {
        if (guestBase % PageSize != 0 || bytes == 0 || bytes % PageSize != 0)
        {
            throw new ArgumentException(message: "Expected a nonempty page-aligned guest range.");
        }

        _ = checked(guestBase + bytes - 1);

        lock (_gate)
        {
            for (var offset = 0UL; offset < bytes; offset += PageSize)
            {
                _pages.Remove(key: (guestBase + offset) / PageSize);
            }
        }
    }
}
