// /*
//  * @file TexturePlane.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\TexturePlane.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Numerics;

namespace IraRationis.Graphics.Textures.Models;

internal sealed record TexturePlane(
    ulong Offset,
    ulong Size,
    ulong Alignment,
    ulong SliceSize,
    uint Bytes,
    uint Block,
    uint Samples,
    uint Mode,
    uint TileWidth,
    uint TileHeight,
    uint TileDepth,
    uint Slices,
    bool Thick,
    uint FirstTail,
    TextureMip[] Mips)
{
    private static readonly string[][] Micro =
    [
        ["x0x1x2x3y0y1y2y3", "--x0x1x2y0y1y2x3", "----x0x1y0y1y2x2", "------x0y0y1x1x2", "--------y0y1x0x1"],
        ["x0x1x2y1y0y2x3y3", "--x0x1x2y0y1y2x3", "----x0x1y0y1x2y2", "------x0y0x1x2y1", "--------x0y0x1y1"],
        ["x0x1z0y0z1y1x2z2", "--x0z0y0z1y1x1z2", "----x0y0z0y1x1z1", "------x0z0y0x1z1", "--------z0y0x0z1"]
    ];

    private uint[][]? _patterns;

    internal bool Addressable
    {
        get
        {
            return Samples == 1 && Mode < 16;
        }
    }

    internal uint[][] Patterns()
    {
        var existing = Volatile.Read(location: ref _patterns);

        if (existing != null)
        {
            return existing;
        }

        uint[][] generated = Mode == 0
            ? [[], [], []]
            :
            [
                Spread(
                    axis: 'x',
                    extent: TileWidth),
                Spread(
                    axis: 'y',
                    extent: TileHeight),
                Spread(
                    axis: 'z',
                    extent: TileDepth)
            ];

        return Interlocked.CompareExchange(
                location1: ref _patterns,
                value: generated,
                comparand: null)
            ?? generated;
    }

    private uint[] Spread(
        char axis,
        uint extent)
    {
        var values = new uint[extent];

        var kind = Thick
            ? 2
            : Mode is 2 or 6 or 10
                ? 1
                : 0;

        var pattern = Micro[kind][BitOperations.Log2(value: Bytes)];

        var order = Thick
            ? "yxz"
            : "yx";

        var index = 0;

        for (var bit = 0; bit < 8; bit++)
        {
            if (pattern[index: bit * 2] != axis)
            {
                continue;
            }

            var source = pattern[index: bit * 2 + 1] - '0';

            index = Math.Max(
                val1: index,
                val2: source + 1);

            for (var addressBits = 0; addressBits < values.Length; addressBits++)
            {
                values[addressBits] |= (((uint)addressBits >> source) & 1U) << bit;
            }
        }

        for (var bit = 8; bit < BitOperations.Log2(value: Alignment); bit++)
        {
            if (order[index: (bit - 8) % order.Length] != axis)
            {
                continue;
            }

            for (var addressBits = 0; addressBits < values.Length; addressBits++)
            {
                values[addressBits] |= (((uint)addressBits >> index) & 1U) << bit;
            }

            index++;
        }

        return values;
    }
}
