// /*
//  * @file NativeWorkgroupImage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeWorkgroupImage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeWorkgroupImage.cs
 * @description Exposes an explicit two-dimensional R32 mip chain to the workgroup reference.
 * @author Damon William
 * @date 2026-12-05
 * @details Callers keep the tightly packed mip contents stable throughout execution.
 */

using System.Numerics;

namespace IraRationis.Shaders.Compute.Workgroups;

public sealed class NativeWorkgroupImage
{
    private const uint MaximumDimension = 16384;

    private readonly uint _height;

    private readonly ReadOnlyMemory<uint>[] _mips;

    private readonly uint _width;

    public NativeWorkgroupImage(
        uint width,
        uint height,
        ReadOnlySpan<ReadOnlyMemory<uint>> mips)
    {
        if (width is 0 or > MaximumDimension
            || height is 0 or > MaximumDimension
            || mips.IsEmpty
            || mips.Length
            > BitOperations.Log2(
                value: Math.Max(
                    val1: width,
                    val2: height))
            + 1)
        {
            throw new ArgumentException(message: "Invalid reference image dimensions or mip count.");
        }

        _width = width;
        _height = height;
        _mips = mips.ToArray();

        for (var level = 0; level < _mips.Length; level++)
        {
            (var mipWidth, var mipHeight) = Dimensions(mip: (uint)level);

            if (_mips[level].Length != mipWidth * mipHeight)
            {
                throw new ArgumentException(message: "Reference image mip does not match its packed R32 extent.");
            }
        }
    }

    internal (uint Width, uint Height) Dimensions(
        uint mip)
    {
        if (mip >= (uint)_mips.Length)
        {
            throw new InvalidDataException(message: $"Reference image mip {mip} is outside the staged view.");
        }

        return (Math.Max(
            val1: 1U,
            val2: _width >> (int)mip), Math.Max(
            val1: 1U,
            val2: _height >> (int)mip));
    }

    internal uint Load(
        uint x,
        uint y,
        uint mip)
    {
        (var width, var height) = Dimensions(mip: mip);

        if (x >= width || y >= height)
        {
            throw new InvalidDataException(message: $"Reference image coordinate ({x},{y}) is outside mip {mip}.");
        }

        return _mips[(int)mip]
            .Span[index: (int)(y * width + x)];
    }
}
