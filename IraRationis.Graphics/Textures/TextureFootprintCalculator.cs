// /*
//  * @file TextureFootprintCalculator.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\TextureFootprintCalculator.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Textures;

internal static class TextureFootprintCalculator
{
    private const uint MaximumExtent = 16384;

    private const uint MaximumMips = 16;

    internal static uint SuggestMode(
        ResourceDescription description)
    {
        return description.Dimension == 2
            ? 0U
            : (description.Flags & 2) != 0
                ? 24U
                : (description.Flags & 1) != 0
                    ? 27U
                    : 5U;
    }

    internal static bool TryCalculate(
        ResourceDescription description,
        out ulong size,
        out ulong alignment)
    {
        size = 0;

        alignment = 0;

        try
        {
            if (!TryCreate(
                    description: description,
                    texture: out var texture))
            {
                return false;
            }

            alignment = Math.Max(
                val1: texture.Alignment,
                val2: description.Alignment);

            size = RoundUp(
                value: texture.Size,
                alignment: alignment);

            return size != 0;
        }
        catch (OverflowException)
        {
            size = 0;

            alignment = 0;

            return false;
        }
        catch (OutOfMemoryException)
        {
            size = 0;

            alignment = 0;

            return false;
        }
    }

    internal static bool TryCreate(
        ResourceDescription description,
        [NotNullWhen(returnValue: true)] out TextureLayout? texture)
    {
        texture = null;

        var dimension = description.Dimension;
        var width = description.Width;
        var height = description.Height;
        var depth = (uint)description.DepthOrArraySize;

        var samples = Math.Max(
            val1: 1U,
            val2: description.SampleCount);

        if (dimension is < 2 or > 4
            || width is 0 or > MaximumExtent
            || height is 0 or > MaximumExtent
            || depth is 0 or > MaximumExtent
            || !BitOperations.IsPow2(value: samples)
            || samples > 8
            || (dimension == 2 && height != 1)
            || (description.Alignment != 0 && !BitOperations.IsPow2(value: description.Alignment)))
        {
            return false;
        }

        var mips = description.MipLevels == 0
            ? (uint)(BitOperations.Log2(
                    value: Math.Max(
                        val1: (uint)width,
                        val2: Math.Max(
                            val1: height,
                            val2: dimension == 4
                                ? depth
                                : 1U)))
                + 1)
            : description.MipLevels;

        if (mips > MaximumMips || (samples != 1 && (dimension != 3 || mips != 1)))
        {
            return false;
        }

        var mode = description.Layout switch
        {
            0 => SuggestMode(description: description),
            1 => 0U,
            >= 0x100 and <= 0x1FF => description.Layout & 0xFF,
            var _ => uint.MaxValue
        };

        var blockLog = mode switch
        {
            0 => 0,
            1 or 2 => 8,
            5 or 6 or >= 21 and <= 23 => 12,
            9 or 10 or 17 or 18 or >= 24 and <= 27 => 16,
            var _ => -1
        };

        if (blockLog < 0 || (dimension == 4 && mode is not (0 or 5 or 9 or 17 or 21 or >= 24 and <= 27)))
        {
            return false;
        }

        (var bytes, var block, var stencil) = description.Format switch
        {
            >= 1 and <= 4 => (16U, 1U, false),
            >= 9 and <= 18 => (8U, 1U, false),
            >= 19 and <= 22 or >= 44 and <= 47 => (4U, 1U, true),
            >= 23 and <= 43 or 67 or >= 87 and <= 93 or 116 or 117 => (4U, 1U, false),
            >= 48 and <= 59 or 85 or 86 or 115 => (2U, 1U, false),
            >= 118 and <= 120 => (2U, 1U, true),
            >= 60 and <= 65 => (1U, 1U, false),
            >= 70 and <= 72 or >= 79 and <= 81 => (8U, 4U, false),
            >= 73 and <= 78 or >= 82 and <= 84 or >= 94 and <= 99 => (16U, 4U, false),
            var _ => (0U, 0U, false)
        };

        // Unsupported formats are not assigned guessed footprints. Linear MSAA
        // is not supported by this port (upstream linear sizing omits samples).
        if (bytes == 0 || (blockLog == 0 && samples != 1))
        {
            return false;
        }

        try
        {
            var first = BuildPlane(
                dimension: dimension,
                width: (uint)width,
                height: height,
                depth: depth,
                mips: mips,
                bytes: bytes,
                block: block,
                samples: samples,
                mode: mode,
                blockLog: blockLog,
                planeOffset: 0);

            var planes = new List<TexturePlane> { first };

            if (stencil)
            {
                planes.Add(
                    item: BuildPlane(
                        dimension: dimension,
                        width: (uint)width,
                        height: height,
                        depth: depth,
                        mips: mips,
                        bytes: 1,
                        block: block,
                        samples: samples,
                        mode: mode,
                        blockLog: blockLog,
                        planeOffset: RoundUp(
                            value: first.Size,
                            alignment: first.Alignment)));
            }

            texture = new TextureLayout(
                Description: description,
                Planes: planes.ToArray(),
                Size: checked(planes[^1].Offset + planes[^1].Size),
                Alignment: first.Alignment);

            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static TexturePlane BuildPlane(
        uint dimension,
        uint width,
        uint height,
        uint depth,
        uint mips,
        uint bytes,
        uint block,
        uint samples,
        uint mode,
        int blockLog,
        ulong planeOffset)
    {
        var entries = new TextureMip[mips];

        var alignment = blockLog == 0
            ? 256UL
            : 1UL << blockLog;

        var elementLog = BitOperations.Log2(value: bytes);
        var sampleLog = BitOperations.Log2(value: samples);
        var thick = dimension == 4 && mode is 5 or 9 or 17 or 21 or 25 or 26;

        uint tileWidth, tileHeight, tileDepth;

        if (blockLog == 0)
        {
            tileWidth = 256 / bytes;

            tileHeight = 1;

            tileDepth = 1;
        }
        else if (thick)
        {
            (var x, var y, var z) = elementLog switch
            {
                0 => (16U, 8U, 8U),
                1 => (8U, 8U, 8U),
                2 => (8U, 8U, 4U),
                3 => (8U, 4U, 4U),
                var _ => (4U, 4U, 4U)
            };

            var amp = (blockLog - 10) / 3;
            var rest = (blockLog - 10) % 3;

            tileWidth = x << amp;

            tileHeight = y << (amp + rest / 2);

            tileDepth = z
                << (amp
                    + (rest != 0
                        ? 1
                        : 0));
        }
        else
        {
            var elementsLog = blockLog - elementLog - sampleLog;

            if (elementsLog < 0)
            {
                throw new OverflowException();
            }

            var wide = (sampleLog & 1) == 0 || (blockLog & 1) != 0;

            var widthLog2 = (elementsLog
                    + (wide
                        ? 1
                        : 0))
                / 2;

            tileWidth = 1U << widthLog2;

            tileHeight = 1U << (elementsLog - widthLog2);

            tileDepth = 1;
        }

        var paddedDepth = (uint)RoundUp(
            value: depth,
            alignment: tileDepth);

        var tailWidth = tileWidth;
        var tailHeight = tileHeight;

        if (!thick || blockLog % 3 == 1)
        {
            tailWidth >>= 1;
        }
        else if (blockLog % 3 == 0)
        {
            tailHeight >>= 1;
        }

        var effective = thick
            ? blockLog - (blockLog - 8) / 3
            : blockLog;

        var maxTail = effective switch
        {
            <= 8 => 0,
            <= 11 => 1 + (1 << (effective - 9)),
            var _ => effective - 4
        };

        var fixedWidth = tailWidth;
        var fixedHeight = tailHeight;

        if (mode == 24 && elementLog <= 1)
        {
            fixedWidth /= 2;

            if (elementLog == 0)
            {
                fixedHeight /= 2;
            }
        }

        var firstTail = mips;
        var chain = 0UL;

        for (var index = 0U; index < mips; index++)
        {
            var paddedWidth = (uint)PaddedDimension(
                extent: width,
                mip: index,
                block: block);

            var paddedHeight = (uint)PaddedDimension(
                extent: height,
                mip: index,
                block: block);

            if (blockLog != 0
                && mips > 1
                && paddedWidth <= fixedWidth
                && paddedHeight <= fixedHeight
                && mips - index <= (uint)maxTail)
            {
                firstTail = index;

                chain = checked(chain + alignment / tileDepth);

                break;
            }

            var pitch = (uint)RoundUp(
                value: paddedWidth,
                alignment: tileWidth);

            var rows = (uint)RoundUp(
                value: paddedHeight,
                alignment: tileHeight);

            var depthPitch = dimension != 4
                ? 1U
                : blockLog == 0 || mips == 1
                    ? paddedDepth
                    : thick
                        ? (uint)RoundUp(
                            value: PaddedDimension(
                                extent: depth,
                                mip: index,
                                block: 1),
                            alignment: tileDepth)
                        : 1U;

            entries[index] = new TextureMip(
                Width: Dimension(
                    extent: width,
                    mip: index,
                    block: block),
                Height: Dimension(
                    extent: height,
                    mip: index,
                    block: block),
                Depth: dimension == 4
                    ? Dimension(
                        extent: depth,
                        mip: index,
                        block: 1)
                    : 1U,
                Pitch: pitch,
                Rows: rows,
                DepthPitch: depthPitch);

            chain = checked(chain + (ulong)pitch * rows * bytes * samples);
        }

        var offset = firstTail < mips
            ? alignment
            : 0UL;

        for (var index = (int)firstTail - 1; index >= 0; index--)
        {
            var mip = entries[index];

            entries[index] = mip with
            {
                Offset = offset
            };

            offset = checked(offset + (ulong)mip.Pitch * mip.Rows * bytes * samples * tileDepth);
        }

        (var microX, var microY, var microZ) = thick
            ? elementLog switch
            {
                0 => (8U, 4U, 8U),
                1 => (4U, 4U, 8U),
                2 => (4U, 4U, 4U),
                3 => (4U, 2U, 4U),
                var _ => (2U, 2U, 4U)
            }
            : elementLog switch
            {
                0 => (16U, 16U, 1U),
                1 => (16U, 8U, 1U),
                2 => (8U, 8U, 1U),
                3 => (8U, 4U, 1U),
                var _ => (4U, 4U, 1U)
            };

        var tailPitch = tailWidth;
        var tailRows = tailHeight;

        for (var index = firstTail; index < mips; index++)
        {
            var tailMipIndex = maxTail - 1 - (int)(index - firstTail);

            var tailOffset = (uint)(tailMipIndex > 6
                ? 16 << tailMipIndex
                : tailMipIndex << 8);

            uint coordinateX = 0, coordinateY = 0;

            for (var bit = 0; bit < 6; bit++)
            {
                coordinateX |= ((tailOffset >> (9 + 2 * bit)) & 1) << bit;

                coordinateY |= ((tailOffset >> (8 + 2 * bit)) & 1) << bit;
            }

            if ((blockLog & 1) != 0)
            {
                (coordinateX, coordinateY) = (coordinateY, coordinateX);

                if ((elementLog & 1) != 0)
                {
                    coordinateY = (coordinateY << 1) | (coordinateX & 1);

                    coordinateX >>= 1;
                }
            }

            entries[index] = new TextureMip(
                Width: Dimension(
                    extent: width,
                    mip: index,
                    block: block),
                Height: Dimension(
                    extent: height,
                    mip: index,
                    block: block),
                Depth: dimension == 4
                    ? Dimension(
                        extent: depth,
                        mip: index,
                        block: 1)
                    : 1U,
                Pitch: tailPitch,
                Rows: tailRows,
                DepthPitch: thick
                    ? (uint)RoundUp(
                        value: PaddedDimension(
                            extent: depth,
                            mip: index,
                            block: 1),
                        alignment: microZ)
                    : 1U,
                Offset: 0,
                InTail: true,
                TailOffset: tailOffset,
                TailX: coordinateX * microX,
                TailY: coordinateY * microY);

            tailPitch = Math.Max(
                val1: tailPitch >> 1,
                val2: microX);

            tailRows = Math.Max(
                val1: tailRows >> 1,
                val2: microY);
        }

        var sliceSize = checked(chain * tileDepth);

        return new TexturePlane(
            Offset: planeOffset,
            Size: checked(chain * paddedDepth),
            Alignment: alignment,
            SliceSize: sliceSize,
            Bytes: bytes,
            Block: block,
            Samples: samples,
            Mode: mode,
            TileWidth: tileWidth,
            TileHeight: tileHeight,
            TileDepth: tileDepth,
            Slices: paddedDepth / tileDepth,
            Thick: thick,
            FirstTail: firstTail,
            Mips: entries);
    }

    private static uint Dimension(
        uint extent,
        uint mip,
        uint block)
    {
        return (Math.Max(
                    val1: 1U,
                    val2: extent >> (int)mip)
                + block
                - 1)
            / block;
    }

    private static ulong PaddedDimension(
        uint extent,
        uint mip,
        uint block)
    {
        var elements = ((ulong)extent + block - 1) / block;
        var divisor = 1UL << (int)mip;

        return (elements + divisor - 1) / divisor;
    }

    private static ulong RoundUp(
        ulong value,
        ulong alignment)
    {
        return checked(value + alignment - 1) & ~(alignment - 1);
    }
}
