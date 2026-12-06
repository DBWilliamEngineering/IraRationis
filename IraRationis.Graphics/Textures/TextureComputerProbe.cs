// /*
//  * @file TextureComputerProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\TextureComputerProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Textures;

internal static unsafe class TextureComputerProbe
{
    private static void Check(
        bool condition,
        string name)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"XG probe failed: {name}.");
        }
    }

    private static nint Slot(
        nint self,
        int slot)
    {
        return (*(nint**)self)[slot];
    }

    internal static void Verify()
    {
        Check(
            condition: sizeof(ResourceDescription) == 56,
            name: "resource description ABI");

        var suggest =
            (delegate* unmanaged[Stdcall]<ResourceDescription*, uint, uint*, int>)TextureComputer
                .SuggestAddress;

        var create =
            (delegate* unmanaged[Stdcall]<ResourceDescription*, nint*, int>)TextureComputer
                .CreateAddress;

        var desc = new ResourceDescription
        {
            Dimension = 3,
            Width = 3840,
            Height = 2160,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = 28,
            SampleCount = 1,
            Flags = 0x300005
        };

        uint mode = 0;

        Check(
            condition: suggest(
                &desc,
                0,
                &mode)
            == 0
            && mode == 0x11B,
            name: "render suggestion");

        desc.Flags = 2;

        Check(
            condition: suggest(
                &desc,
                0,
                &mode)
            == 0
            && mode == 0x118,
            name: "depth suggestion");

        desc.Flags = 0;

        Check(
            condition: suggest(
                &desc,
                0,
                &mode)
            == 0
            && mode == 0x105,
            name: "standard suggestion");

        desc.Dimension = 2;

        Check(
            condition: suggest(
                &desc,
                0,
                &mode)
            == 0
            && mode == 0x100,
            name: "1D suggestion");

        Check(
            condition: suggest(
                null,
                0,
                &mode)
            != 0,
            name: "null description");

        desc.Dimension = 3;

        desc.Flags = 0x300005;

        Check(
            condition: TextureFootprintCalculator.TryCalculate(
                description: desc,
                size: out var size,
                alignment: out var alignment)
            && size == 33423360
            && alignment == 65536,
            name: "4K resource regression");

        desc.Width = 256;

        desc.Height = 256;

        desc.Format = 98;

        desc.Flags = 0;

        desc.Layout = 0x10A;

        desc.MipLevels = 0;

        nint self = 0;

        Check(
            condition: create(
                &desc,
                &self)
            == 0
            && self != 0,
            name: "BC7 computer creation");

        try
        {
            var get = (delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(
                self: self,
                slot: 2);

            var output = stackalloc byte[0x1B40];

            Check(
                condition: get(
                    self,
                    output)
                == 0,
                name: "layout output");

            Check(
                condition: *(ulong*)output == 131072
                && *(ulong*)(output + 8) == 65536
                && *(uint*)(output + 16) == 9
                && *(uint*)(output + 20) == 1,
                name: "BC7 chain size");

            var plane = output + 24;
            var mip = plane + 56;

            Check(
                condition: *(uint*)(plane + 44) == 1 && *(uint*)(plane + 48) == 8,
                name: "BC7 mip tail count");

            Check(
                condition: *(ulong*)(mip + 8) == 65536 && *(uint*)(mip + 28) == 1024,
                name: "BC7 mip 0 offset and pitch");

            Check(
                condition: *(ulong*)(mip + 0x70 + 8) == 32768 && *(uint*)(mip + 0x70 + 100) == 1,
                name: "BC7 mip tail offset");

            var into = (delegate* unmanaged[Stdcall]<nint, byte*, uint, uint, byte*, uint, uint, int>)Slot(
                self: self,
                slot: 8);

            var from =
                (delegate* unmanaged[Stdcall]<nint, byte*, uint, uint, uint, byte*, uint, uint, int>)Slot(
                    self: self,
                    slot: 9);

            var tiled = new byte[131072];

            fixed (byte* tile = tiled)
            {
                for (var index = 0U; index < 9; index++)
                {
                    var mipRecord = mip + index * 0x70;
                    var row = *(uint*)(mipRecord + 48) * 16;
                    var height = *(uint*)(mipRecord + 52);
                    var source = new byte[row * height];
                    var destination = new byte[source.Length];

                    for (var byteIndex = 0; byteIndex < source.Length; byteIndex++)
                    {
                        source[byteIndex] = (byte)((uint)byteIndex ^ index);
                    }

                    fixed (byte* sourcePointer = source, destinationPointer = destination)
                    {
                        Check(
                            condition: into(
                                self,
                                tile,
                                0,
                                index,
                                sourcePointer,
                                row,
                                0)
                            == 0,
                            name: "tile mip");

                        Check(
                            condition: from(
                                self,
                                destinationPointer,
                                0,
                                index,
                                0,
                                tile,
                                row,
                                0)
                            == 0,
                            name: "detile mip");

                        Check(
                            condition: source
                                .AsSpan()
                                .SequenceEqual(other: destination),
                            name: "BC7 round trip");
                    }
                }
            }

            uint tiles = 0, count = 4;

            var packed = stackalloc byte[12];
            var shape = stackalloc uint[3];
            var subs = stackalloc byte[48];

            var tiling =
                (delegate* unmanaged[Stdcall]<nint, uint*, byte*, uint*, uint*, uint, byte*, int>)Slot(
                    self: self,
                    slot: 10);

            Check(
                condition: tiling(
                    self,
                    &tiles,
                    packed,
                    shape,
                    &count,
                    0,
                    subs)
                == 0
                && tiles == 2
                && packed[0] == 1
                && packed[1] == 8
                && *(uint*)(packed + 4) == 1
                && shape[0] == 256
                && shape[1] == 256
                && count == 1
                && *(uint*)(subs + 8) == 1,
                name: "64 KiB tile layout");
        }
        finally
        {
            Check(
                condition: ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                    self: self,
                    slot: 1))(self)
                == 0,
                name: "release");
        }

        desc.Width = 128;

        desc.Height = 4;

        desc.Format = 11;

        desc.Layout = 0x100;

        desc.MipLevels = 1;

        self = 0;

        Check(
            condition: create(
                &desc,
                &self)
            == 0
            && self != 0,
            name: "linear computer creation");

        try
        {
            var offset =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, ulong, uint, uint, uint, uint*, ulong>)Slot(
                    self: self,
                    slot: 6);

            uint bit = 7;

            Check(
                condition: offset(
                    self,
                    0,
                    0,
                    3,
                    1,
                    0,
                    0,
                    &bit)
                == 1048
                && bit == 0,
                name: "linear offset");

            Check(
                condition: offset(
                    self,
                    0,
                    0,
                    128,
                    0,
                    0,
                    0,
                    null)
                == 0,
                name: "outside texture");
        }
        finally
        {
            Check(
                condition: ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                    self: self,
                    slot: 1))(self)
                == 0,
                name: "linear release");
        }

        desc.Format = 0;

        Check(
            condition: create(
                &desc,
                &self)
            != 0
            && self == 0,
            name: "invalid format");
    }
}
