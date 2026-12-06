// /*
//  * @file RecordedRootState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\RecordedRootState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file RecordedRootState.cs
 * @description Records managed root arguments for a guest command list.
 * @author Damon William
 * @date 2026-12-04
 * @details Tracks explicit writes to each constant word so unset arguments cannot supply execution values.
 */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Commands;

internal sealed class RecordedRootState
{
    public const uint MaximumParameters = 64;

    public const uint MaximumConstantWords = 64;

    public readonly Dictionary<uint, ulong> Tables = new();

    public readonly Dictionary<uint, (uint Kind, ulong Address)> Views = new();

    private readonly Dictionary<uint, (uint[] Words, ulong WrittenMask)> _constants = new();

    public nint Signature;

    public IReadOnlyDictionary<uint, (uint[] Words, ulong WrittenMask)> Constants
    {
        get
        {
            return _constants;
        }
    }

    public void SetConstants(
        uint slot,
        int offset,
        ReadOnlySpan<uint> values)
    {
        if (values.IsEmpty)
        {
            return;
        }

        ref var constants = ref CollectionsMarshal.GetValueRefOrAddDefault(
            dictionary: _constants,
            key: slot,
            exists: out var _);

        constants.Words ??= new uint[MaximumConstantWords];
        values.CopyTo(destination: constants.Words.AsSpan(start: offset));

        constants.WrittenMask |= WordMask(
            offset: offset,
            count: values.Length);
    }

    public bool TryGetFirstConstant(
        uint slot,
        out uint value)
    {
        value = 0;

        if (!TryGetConstants(
                slot: slot,
                offset: 0,
                count: 1,
                words: out var words))
        {
            return false;
        }

        value = words[index: 0];

        return true;
    }

    public bool TryGetConstants(
        uint slot,
        int offset,
        int count,
        out ReadOnlySpan<uint> words)
    {
        words = default(ReadOnlySpan<uint>);

        if (slot >= MaximumParameters
            || offset < 0
            || count <= 0
            || count > (int)MaximumConstantWords - offset
            || !_constants.TryGetValue(
                key: slot,
                value: out var constants))
        {
            return false;
        }

        var required = WordMask(
            offset: offset,
            count: count);

        if ((constants.WrittenMask & required) != required)
        {
            return false;
        }

        words = constants.Words.AsSpan(
            start: offset,
            length: count);

        return true;
    }

    private static ulong WordMask(
        int offset,
        int count)
    {
        return (ulong.MaxValue >> ((int)MaximumConstantWords - count)) << offset;
    }

    public void ClearArguments()
    {
        Tables.Clear();

        _constants.Clear();

        Views.Clear();
    }
}
