// /*
//  * @file MappedViewIndex.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\MappedViewIndex.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Memory.Models;

namespace IraRationis.HLE.Memory;

/// <summary>
///     Indexes disjoint, half-open mapped views. The owner serializes all access.
///     Values remain owned by the caller; removing a view does not dispose its value.
/// </summary>
internal sealed class MappedViewIndex<T> where T : class
{
    private readonly SortedSet<MappedViewEntry<T>> _entries = [with(comparer: MappedViewEntryComparer<T>.Instance)];

    public void Add(
        ulong address,
        ulong size,
        T value)
    {
        // O(log n), where n is the number of mapped views.
        ArgumentNullException.ThrowIfNull(argument: value);

        if (size == 0 || size > ulong.MaxValue - address)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(size));
        }

        var previous = FindAtOrBefore(address: address);

        if (previous.Size != 0 && address - previous.Address < previous.Size)
        {
            throw new ArgumentException(
                message: "The mapped view overlaps an existing view.",
                paramName: nameof(address));
        }

        var next = _entries.GetViewBetween(
                lowerValue: new MappedViewEntry<T>(
                    Address: address,
                    Size: 0,
                    Value: null),
                upperValue: new MappedViewEntry<T>(
                    Address: ulong.MaxValue,
                    Size: 0,
                    Value: null))
            .Min;

        if (next.Size != 0 && next.Address - address < size)
        {
            throw new ArgumentException(
                message: "The mapped view overlaps an existing view.",
                paramName: nameof(size));
        }

        if (!_entries.Add(
                item: new MappedViewEntry<T>(
                    Address: address,
                    Size: size,
                    Value: value)))
        {
            throw new ArgumentException(
                message: "A mapped view already starts at this address.",
                paramName: nameof(address));
        }
    }

    public bool Remove(
        ulong address)
    {
        return _entries.Remove(
            item: new MappedViewEntry<T>(
                Address: address,
                Size: 0,
                Value: null));
    }

    public bool TryGetContaining(
        ulong address,
        out KeyValuePair<ulong, T> view)
    {
        var previous = FindAtOrBefore(address: address);

        if (previous.Size != 0 && address - previous.Address < previous.Size)
        {
            view = new KeyValuePair<ulong, T>(
                key: previous.Address,
                value: previous.Value!);

            return true;
        }

        view = default(KeyValuePair<ulong, T>);

        return false;
    }

    public KeyValuePair<ulong, T>[] SnapshotOverlaps(
        ulong address,
        ulong size)
    {
        // O(log n + k) lookup and O(k) snapshot storage for k overlapping views.
        if (size > ulong.MaxValue - address)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(size));
        }

        if (size == 0 || _entries.Count == 0)
        {
            return [];
        }

        List<KeyValuePair<ulong, T>>? overlaps = null;
        var previous = FindAtOrBefore(address: address);

        if (previous.Size != 0 && previous.Address < address && address - previous.Address < previous.Size)
        {
            overlaps =
            [
                new KeyValuePair<ulong, T>(
                    key: previous.Address,
                    value: previous.Value!)
            ];
        }

        // GetViewBetween includes both bounds. Exclude the query's end address.
        // Do not read the subset's Count: it walks the subset to compute it.
        var candidates = _entries.GetViewBetween(
            lowerValue: new MappedViewEntry<T>(
                Address: address,
                Size: 0,
                Value: null),
            upperValue: new MappedViewEntry<T>(
                Address: address + size - 1,
                Size: 0,
                Value: null));

        foreach (var candidate in candidates)
        {
            overlaps ??= [];

            overlaps.Add(
                item: new KeyValuePair<ulong, T>(
                    key: candidate.Address,
                    value: candidate.Value!));
        }

        if (overlaps is null)
        {
            return [];
        }

        // Capture references before the owner unmaps, removes or splits views.
        return [.. overlaps];
    }

    private MappedViewEntry<T> FindAtOrBefore(
        ulong address)
    {
        // O(log n); a predecessor search avoids scanning unrelated views.
        // Size zero marks an empty result or a search bound, never a stored view.
        return _entries.GetViewBetween(
                lowerValue: default(MappedViewEntry<T>),
                upperValue: new MappedViewEntry<T>(
                    Address: address,
                    Size: 0,
                    Value: null))
            .Max;
    }
}
