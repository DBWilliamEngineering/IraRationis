// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;

namespace IraRationis.Graphics.Resources;

/// <summary>Bounded canonical immutable plans. Callers build outside the cache lock.</summary>
internal sealed class BoundedPlanCache<TKey, TPlan> where TKey : notnull where TPlan : class
{
    private readonly int _capacity;
    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries;
    private readonly LinkedList<Entry> _recency = new();

    internal BoundedPlanCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
        _entries = new Dictionary<TKey, LinkedListNode<Entry>>(capacity);
    }

    internal bool TryGet(TKey key, [NotNullWhen(true)] out TPlan? plan)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                plan = null;
                return false;
            }

            Touch(node);
            plan = node.Value.Plan;
            return true;
        }
    }

    internal TPlan Publish(TKey key, TPlan candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                Touch(node);
                return node.Value.Plan;
            }

            if (_entries.Count == _capacity)
            {
                var victim = _recency.First!;
                _recency.RemoveFirst();
                _entries.Remove(victim.Value.Key);
            }

            var added = _recency.AddLast(new Entry(key, candidate));
            _entries.Add(key, added);
            return candidate;
        }
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        if (!ReferenceEquals(node, _recency.Last))
        {
            _recency.Remove(node);
            _recency.AddLast(node);
        }
    }

    private sealed record Entry(TKey Key, TPlan Plan);
}
