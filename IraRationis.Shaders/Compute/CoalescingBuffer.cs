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

    public CoalescingBuffer(Span<uint> words, Span<uint> accesses, Span<ulong> writes)
    {
        _words = words;
        _accesses = accesses;
        _writes = writes;
    }

    public void BeginPhase()
    {
        _phase += PhaseIncrement;
    }

    public bool TryRead(uint offset, uint lane, out uint value)
    {
        value = 0;

        if (!TryGetIndex(offset, out var index))
        {
            return false;
        }

        var access = _accesses[index];
        var owner = lane + 1;

        if (access < _phase)
        {
            _accesses[index] = _phase | owner;
        }
        else if ((access & ReaderMask) != owner)
        {
            if ((access & WriterFlag) != 0)
            {
                return false;
            }

            _accesses[index] = _phase | MultipleReaders;
        }

        value = _words[index];

        return true;
    }

    public bool TryWritePair(uint header, uint footer, uint lane, uint value)
    {
        if (!TryGetIndex(header, out var headerIndex) || !TryGetIndex(footer, out var footerIndex) ||
            !CanWrite(headerIndex, lane) || !CanWrite(footerIndex, lane))
        {
            return false;
        }

        Write(headerIndex, lane, value);
        Write(footerIndex, lane, value);

        return true;
    }

    private bool TryGetIndex(uint offset, out int index)
    {
        index = (int)(offset / sizeof(uint));

        return (offset & (sizeof(uint) - 1)) == 0 && index < _words.Length;
    }

    private bool CanWrite(int index, uint lane)
    {
        var access = _accesses[index];

        return access < _phase || (access & ReaderMask) == lane + 1;
    }

    private void Write(int index, uint lane, uint value)
    {
        _accesses[index] = _phase | WriterFlag | (lane + 1);
        _words[index] = value;
        _writes[index / 64] |= 1UL << (index % 64);
    }
}
