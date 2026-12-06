// /*
//  * @file BoundedPlanCache.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\BoundedPlanCache.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics.CodeAnalysis;

namespace IraRationis.Graphics.Resources;

/// <summary>Bounded canonical immutable plans. Callers build outside the cache lock.</summary>
internal sealed class BoundedPlanCache<TKey, TPlan> where TKey : notnull where TPlan : class
{
    private readonly int _capacity;

    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;

    private readonly Lock _gate = new();

    private readonly LinkedList<Entry> _recency = new();

    internal BoundedPlanCache(
        int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: capacity,
            other: 1);

        _capacity = capacity;
        _entries = new Dictionary<TKey, LinkedListNode<Entry>>(capacity: capacity);
    }

    internal bool TryGet(
        TKey key,
        [NotNullWhen(returnValue: true)] out TPlan? plan)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(
                    key: key,
                    value: out var node))
            {
                plan = null;

                return false;
            }

            Touch(node: node);
            plan = node.Value.Plan;

            return true;
        }
    }

    internal TPlan Publish(
        TKey key,
        TPlan candidate)
    {
        ArgumentNullException.ThrowIfNull(argument: candidate);

        lock (_gate)
        {
            if (_entries.TryGetValue(
                    key: key,
                    value: out var node))
            {
                Touch(node: node);

                return node.Value.Plan;
            }

            if (_entries.Count == _capacity)
            {
                var victim = _recency.First!;
                _recency.RemoveFirst();
                _entries.Remove(key: victim.Value.Key);
            }

            var added = _recency.AddLast(
                value: new Entry(
                    Key: key,
                    Plan: candidate));

            _entries.Add(
                key: key,
                value: added);

            return candidate;
        }
    }

    private void Touch(
        LinkedListNode<Entry> node)
    {
        if (!ReferenceEquals(
                objA: node,
                objB: _recency.Last))
        {
            _recency.Remove(node: node);
            _recency.AddLast(node: node);
        }
    }

    private sealed record Entry(
        TKey Key,
        TPlan Plan);
}
