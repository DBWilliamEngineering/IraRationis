/*
 * @file RecordedRootState.cs
 * @description Records managed root arguments for a guest command list.
 * @author Damon William
 * @date 2026-12-04
 * @details Tracks explicit writes to the first constant word so an unset argument cannot supply an execution value.
 */

namespace IraRationis.Graphics.Commands;

internal sealed class RecordedRootState
{
    public const uint MaximumParameters = 64;
    public const uint MaximumConstantWords = 64;

    private ulong _slotsWithFirstConstant;
    private readonly Dictionary<uint, uint[]> _constants = new();

    public readonly Dictionary<uint, ulong> Tables = new();
    public readonly Dictionary<uint, (uint Kind, ulong Address)> Views = new();
    public nint Signature;

    public IReadOnlyDictionary<uint, uint[]> Constants
    {
        get
        {
            return _constants;
        }
    }

    public void SetConstants(uint slot, int offset, ReadOnlySpan<uint> values)
    {
        if (!_constants.TryGetValue(slot, out var words))
        {
            words = new uint[MaximumConstantWords];

            _constants.Add(slot, words);
        }

        values.CopyTo(words.AsSpan(offset));

        if (offset == 0 && !values.IsEmpty)
        {
            _slotsWithFirstConstant |= 1UL << (int)slot;
        }
    }

    public bool TryGetFirstConstant(uint slot, out uint value)
    {
        value = 0;

        if (slot >= MaximumParameters || (_slotsWithFirstConstant & (1UL << (int)slot)) == 0)
        {
            return false;
        }

        value = _constants[slot][0];

        return true;
    }

    public void ClearArguments()
    {
        Tables.Clear();

        _constants.Clear();

        _slotsWithFirstConstant = 0;

        Views.Clear();
    }
}
