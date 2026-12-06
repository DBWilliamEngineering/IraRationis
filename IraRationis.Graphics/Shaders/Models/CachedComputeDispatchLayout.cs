// /*
//  * @file CachedComputeDispatchLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\CachedComputeDispatchLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file CachedComputeDispatchLayout.cs
 * @description Reads a cached compute pipeline's thread-group and wave configuration.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;

namespace IraRationis.Graphics.Shaders.Models;

public readonly record struct CachedComputeDispatchLayout(
    ushort ThreadsX,
    ushort ThreadsY,
    ushort ThreadsZ,
    ushort Flags)
{
    private const int StateBytes = 28;

    private const uint StateVersion = 0x4005CF00;

    private const uint StateLayout = 0x6C090102;

    private const int LayoutOffset = sizeof(uint);

    private const int ThreadDimensionsOffset = 0x0C;

    private const ushort Wave32Flag = 1 << 4;

    private const int MaximumThreadsPerGroup = 1024;

    public bool Wave32
    {
        get
        {
            return (Flags & Wave32Flag) != 0;
        }
    }

    public static bool TryRead(
        ReadOnlySpan<byte> state,
        out CachedComputeDispatchLayout dispatch)
    {
        dispatch = default(CachedComputeDispatchLayout);

        if (state.Length != StateBytes
            || BinaryPrimitives.ReadUInt32LittleEndian(source: state) != StateVersion
            || BinaryPrimitives.ReadUInt32LittleEndian(source: state[LayoutOffset..]) != StateLayout)
        {
            return false;
        }

        var dimensions = state[ThreadDimensionsOffset..];
        var threadsX = BinaryPrimitives.ReadUInt16LittleEndian(source: dimensions);
        var threadsY = BinaryPrimitives.ReadUInt16LittleEndian(source: dimensions[sizeof(ushort)..]);
        var threadsZ = BinaryPrimitives.ReadUInt16LittleEndian(source: dimensions[(2 * sizeof(ushort))..]);
        var threadCount = (ulong)threadsX * threadsY * threadsZ;

        if (threadCount is 0 or > MaximumThreadsPerGroup)
        {
            return false;
        }

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(source: dimensions[(3 * sizeof(ushort))..]);

        dispatch = new CachedComputeDispatchLayout(
            ThreadsX: threadsX,
            ThreadsY: threadsY,
            ThreadsZ: threadsZ,
            Flags: flags);

        return true;
    }
}
