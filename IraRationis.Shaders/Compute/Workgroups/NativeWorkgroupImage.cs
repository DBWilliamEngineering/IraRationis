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
    private readonly ReadOnlyMemory<uint>[] _mips;
    private readonly uint _width;
    private readonly uint _height;

    public NativeWorkgroupImage(uint width, uint height, ReadOnlySpan<ReadOnlyMemory<uint>> mips)
    {
        if (width is 0 or > MaximumDimension || height is 0 or > MaximumDimension || mips.IsEmpty ||
            mips.Length > BitOperations.Log2(Math.Max(width, height)) + 1)
        {
            throw new ArgumentException("Invalid reference image dimensions or mip count.");
        }

        _width = width;
        _height = height;
        _mips = mips.ToArray();

        for (var level = 0; level < _mips.Length; level++)
        {
            var (mipWidth, mipHeight) = Dimensions((uint)level);

            if (_mips[level].Length != mipWidth * mipHeight)
            {
                throw new ArgumentException("Reference image mip does not match its packed R32 extent.");
            }
        }
    }

    internal (uint Width, uint Height) Dimensions(uint mip)
    {
        if (mip >= (uint)_mips.Length)
        {
            throw new InvalidDataException($"Reference image mip {mip} is outside the staged view.");
        }

        return (Math.Max(1U, _width >> (int)mip), Math.Max(1U, _height >> (int)mip));
    }

    internal uint Load(uint x, uint y, uint mip)
    {
        var (width, height) = Dimensions(mip);

        if (x >= width || y >= height)
        {
            throw new InvalidDataException($"Reference image coordinate ({x},{y}) is outside mip {mip}.");
        }

        return _mips[(int)mip].Span[(int)(y * width + x)];
    }
}
