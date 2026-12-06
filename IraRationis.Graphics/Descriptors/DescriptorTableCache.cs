// /*
//  * @file DescriptorTableCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\DescriptorTableCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Descriptors.Models;

namespace IraRationis.Graphics.Descriptors;

/// <summary>
///     Fixed-size shader-visible table allocator for a single monotonic completion
///     timeline. A table occupies three contiguous descriptors. Cache hits never
///     rewrite descriptors; misses may overwrite only idle, completed slots.
///     All native resource references must remain alive externally until completion.
/// </summary>
internal sealed class DescriptorTableCache
{
    internal const int DescriptorsPerTable = 3;

    private readonly DescriptorBindingCatalog _catalog;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private readonly DescriptorTableCacheSlot[] _slots;

    private ulong _completed;

    private ulong _lastSubmitted;

    internal DescriptorTableCache(
        DescriptorBindingCatalog catalog,
        int capacity)
    {
        ArgumentNullException.ThrowIfNull(argument: catalog);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: capacity,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: capacity,
            other: 4096);

        _catalog = catalog;
        _slots = new DescriptorTableCacheSlot[capacity];

        for (var index = 0; index < capacity; index++)
        {
            _slots[index] = new DescriptorTableCacheSlot();
        }
    }

    internal int Hits
    {
        get;

        private set;
    }

    internal int Misses
    {
        get;

        private set;
    }

    internal int Materializations
    {
        get;

        private set;
    }

    internal int Backpressure
    {
        get;

        private set;
    }

    internal DescriptorTableCacheLease? TryAcquire(
        ComputeBufferTable table)
    {
        CheckOwner();

        _catalog.Validate(table: table);

        var candidate = -1;

        for (var index = 0; index < _slots.Length; index++)
        {
            var slot = _slots[index];

            if (slot.Active is not null || slot.Fence > _completed)
            {
                continue;
            }

            if (slot.Ready && slot.Table == table)
            {
                Hits++;

                return Activate(
                    index: index,
                    table: table,
                    requiresMaterialization: false);
            }

            if (candidate < 0 || (!_slots[index].Ready && _slots[candidate].Ready))
            {
                candidate = index;
            }
        }

        if (candidate < 0)
        {
            Backpressure++;

            return null;
        }

        Misses++;

        var replacement = _slots[candidate];

        replacement.Ready = false;
        replacement.Table = table;

        return Activate(
            index: candidate,
            table: table,
            requiresMaterialization: true);
    }

    internal void MarkMaterialized(
        DescriptorTableCacheLease lease)
    {
        var slot = Resolve(lease: lease);

        if (!lease.RequiresMaterialization || slot.Ready)
        {
            throw new InvalidOperationException(message: "Descriptor table materialization is not pending.");
        }

        _catalog.Validate(table: lease.Table);

        slot.Ready = true;

        Materializations++;
    }

    internal void MarkSubmitted(
        DescriptorTableCacheLease lease,
        ulong fence)
    {
        var slot = Resolve(lease: lease);

        if (!slot.Ready || fence == ulong.MaxValue || fence <= _completed || fence <= _lastSubmitted)
        {
            throw new InvalidOperationException(
                message: "Descriptor table is not ready or submission fence is invalid.");
        }

        _catalog.Validate(table: lease.Table);

        slot.Fence = fence;
        slot.Active = null;

        _lastSubmitted = fence;
    }

    internal void Cancel(
        DescriptorTableCacheLease lease)
    {
        var slot = Resolve(lease: lease);

        _catalog.Unpin(table: lease.Table);

        slot.Active = null;
    }

    internal void Collect(
        ulong completedFence)
    {
        CheckOwner();

        if (completedFence == ulong.MaxValue || completedFence < _completed || completedFence > _lastSubmitted)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(completedFence));
        }

        foreach (var slot in _slots)
        {
            if (slot.Fence == 0 || slot.Fence > completedFence)
            {
                continue;
            }

            _catalog.Unpin(table: slot.Table);

            slot.Fence = 0;
        }

        _completed = completedFence;
    }

    internal void EnsureIdle()
    {
        CheckOwner();

        foreach (var slot in _slots)
        {
            if (slot.Active is not null || slot.Fence > _completed)
            {
                throw new InvalidOperationException(
                    message: "Descriptor tables still have active or in-flight leases.");
            }
        }
    }

    private DescriptorTableCacheLease Activate(
        int index,
        ComputeBufferTable table,
        bool requiresMaterialization)
    {
        var lease = new DescriptorTableCacheLease(
            slotIndex: index,
            table: table,
            requiresMaterialization: requiresMaterialization);

        _catalog.Pin(table: table);

        _slots[index].Active = lease;

        return lease;
    }

    private DescriptorTableCacheSlot Resolve(
        DescriptorTableCacheLease lease)
    {
        CheckOwner();

        ArgumentNullException.ThrowIfNull(argument: lease);

        if ((uint)lease.SlotIndex >= (uint)_slots.Length
            || !ReferenceEquals(
                objA: _slots[lease.SlotIndex].Active,
                objB: lease))
        {
            throw new InvalidOperationException(message: "Descriptor lease is stale or belongs to a different cache.");
        }

        return _slots[lease.SlotIndex];
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "Descriptor table cache is owned by its creating thread.");
        }
    }
}
