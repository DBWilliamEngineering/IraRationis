// /*
//  * @file CoalescingBuffer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\CoalescingBuffer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file CoalescingBuffer.cs
 * @description Stages coalescer writes and checks independence between lanes in each native barrier interval.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute;

internal ref struct CoalescingBuffer
{
    private const uint ReaderMask = 0x7FF;

    private const uint MultipleReaders = ReaderMask;

    private const uint WriterFlag = 0x800;

    private const uint PhaseIncrement = 0x1000;

    private readonly Span<uint> _words;

    private readonly Span<uint> _accesses;

    private readonly Span<ulong> _writes;

    private uint _phase;

    public CoalescingBuffer(
        Span<uint> words,
        Span<uint> accesses,
        Span<ulong> writes)
    {
        _words = words;
        _accesses = accesses;
        _writes = writes;
    }

    public void BeginPhase()
    {
        _phase += PhaseIncrement;
    }

    public bool TryRead(
        uint offset,
        uint lane,
        out uint value)
    {
        value = 0;

        if (!TryGetIndex(
                offset: offset,
                index: out var index))
        {
            return false;
        }

        var access = _accesses[index: index];
        var owner = lane + 1;

        if (access < _phase)
        {
            _accesses[index: index] = _phase | owner;
        }
        else if ((access & ReaderMask) != owner)
        {
            if ((access & WriterFlag) != 0)
            {
                return false;
            }

            _accesses[index: index] = _phase | MultipleReaders;
        }

        value = _words[index: index];

        return true;
    }

    public bool TryWritePair(
        uint header,
        uint footer,
        uint lane,
        uint value)
    {
        if (!TryGetIndex(
                offset: header,
                index: out var headerIndex)
            || !TryGetIndex(
                offset: footer,
                index: out var footerIndex)
            || !CanWrite(
                index: headerIndex,
                lane: lane)
            || !CanWrite(
                index: footerIndex,
                lane: lane))
        {
            return false;
        }

        Write(
            index: headerIndex,
            lane: lane,
            value: value);

        Write(
            index: footerIndex,
            lane: lane,
            value: value);

        return true;
    }

    private bool TryGetIndex(
        uint offset,
        out int index)
    {
        index = (int)(offset / sizeof(uint));

        return (offset & (sizeof(uint) - 1)) == 0 && index < _words.Length;
    }

    private bool CanWrite(
        int index,
        uint lane)
    {
        var access = _accesses[index: index];

        return access < _phase || (access & ReaderMask) == lane + 1;
    }

    private void Write(
        int index,
        uint lane,
        uint value)
    {
        _accesses[index: index] = _phase | WriterFlag | (lane + 1);
        _words[index: index] = value;
        _writes[index: index / 64] |= 1UL << (index % 64);
    }
}
