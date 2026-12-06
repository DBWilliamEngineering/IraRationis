// /*
//  * @file TextureComputer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\TextureComputer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Textures;

public static unsafe class TextureComputer
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int NotImplemented = unchecked((int)0x80004001);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    private const int Failed = unchecked((int)0x80004005);

    private const int LayoutSize = 0x1B40;

    private const int PlaneSize = 0x6C8;

    private const int MipSize = 0x70;

    private static readonly nint Vtable = BuildTable();

    public static nint SuggestAddress
    {
        get
        {
            return (nint)(delegate* unmanaged[Stdcall]<ResourceDescription*, uint, uint*, int>)
                &Suggest;
        }
    }

    public static nint CreateAddress
    {
        get
        {
            return (nint)(delegate* unmanaged[Stdcall]<ResourceDescription*, nint*, int>)&Create;
        }
    }

    private static nint BuildTable()
    {
        var table = (nint*)NativeMemory.AllocZeroed(
            elementCount: 13,
            elementSize: (nuint)sizeof(nint));

        for (var index = 0; index < 13; index++)
        {
            table[index] = (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, int>)&Unused;
        }

        table[0] = (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, uint>)&AddRef;

        table[1] = (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, uint>)&Release;

        table[2] = (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, byte*, int>)&GetLayout;

        table[6] =
            (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, uint, uint, ulong, uint, uint, uint, uint*,
                ulong>)
            &ElementOffset;

        table[8] =
            (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, byte*, uint, uint, byte*, uint, uint, int>)
            &CopyInto;

        table[9] =
            (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, byte*, uint, uint, uint, byte*, uint, uint, int
                >)&CopyFrom;

        table[10] =
            (nint)(delegate* unmanaged[Stdcall]<NativeTextureComputer*, uint*, byte*, uint*, uint*, uint, byte*, int>)
            &Tiling;

        return (nint)table;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Suggest(
        ResourceDescription* desc,
        uint flags,
        uint* output)
    {
        if (desc == null || output == null)
        {
            return InvalidArgument;
        }

        *output = 0x100 | TextureFootprintCalculator.SuggestMode(description: *desc);

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Create(
        ResourceDescription* desc,
        nint* output)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        NativeTextureComputer* computer = null;

        var handle = default(GCHandle);

        try
        {
            if (desc == null
                || !TextureFootprintCalculator.TryCreate(
                    description: *desc,
                    texture: out var texture)
                || texture.Planes[0].Mips.Length > 15)
            {
                return InvalidArgument;
            }

            handle = GCHandle.Alloc(value: texture);

            computer = (NativeTextureComputer*)NativeMemory.AllocZeroed(
                byteCount: (nuint)sizeof(NativeTextureComputer));

            computer->Table = Vtable;

            computer->References = 1;

            computer->Handle = GCHandle.ToIntPtr(value: handle);

            *output = (nint)computer;

            return 0;
        }
        catch (OutOfMemoryException)
        {
            if (handle.IsAllocated)
            {
                handle.Free();
            }

            NativeMemory.Free(ptr: computer);

            return OutOfMemory;
        }
    }

    private static TextureLayout State(
        NativeTextureComputer* self)
    {
        return (TextureLayout)GCHandle.FromIntPtr(value: self->Handle)
            .Target!;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(
        NativeTextureComputer* self)
    {
        return (uint)Interlocked.Increment(location: ref self->References);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(
        NativeTextureComputer* self)
    {
        var remaining = Interlocked.Decrement(location: ref self->References);

        if (remaining == 0)
        {
            GCHandle
                .FromIntPtr(value: self->Handle)
                .Free();

            NativeMemory.Free(ptr: self);
        }

        return (uint)remaining;
    }

    private static void U32(
        byte* output,
        int offset,
        uint value)
    {
        Unsafe.WriteUnaligned(
            destination: output + offset,
            value: value);
    }

    private static void U64(
        byte* output,
        int offset,
        ulong value)
    {
        Unsafe.WriteUnaligned(
            destination: output + offset,
            value: value);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetLayout(
        NativeTextureComputer* self,
        byte* output)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        var texture = State(self: self);
        var desc = texture.Description;
        var mips = (uint)texture.Planes[0].Mips.Length;

        new Span<byte>(
            pointer: output,
            length: LayoutSize).Clear();

        U64(
            output: output,
            offset: 0,
            value: texture.Size);

        U64(
            output: output,
            offset: 8,
            value: texture.Alignment);

        U32(
            output: output,
            offset: 16,
            value: mips);

        U32(
            output: output,
            offset: 20,
            value: (uint)texture.Planes.Length);

        U32(
            output: output,
            offset: 0x1B38,
            value: desc.Dimension);

        for (var index = 0; index < texture.Planes.Length; index++)
        {
            var planeLayout = texture.Planes[index];
            var plane = output + 24 + index * PlaneSize;
            var depth = (desc.Flags & 2) != 0 && (texture.Planes.Length > 1 || mips == 1);

            U32(
                output: plane,
                offset: 0,
                value: index != 0
                    ? 8U
                    : depth
                        ? 7U
                        : 1U);

            U64(
                output: plane,
                offset: 8,
                value: planeLayout.Size);

            U64(
                output: plane,
                offset: 16,
                value: planeLayout.SliceSize);

            U64(
                output: plane,
                offset: 24,
                value: planeLayout.Offset);

            U64(
                output: plane,
                offset: 32,
                value: planeLayout.Alignment);

            U32(
                output: plane,
                offset: 40,
                value: planeLayout.Bytes);

            U32(
                output: plane,
                offset: 44,
                value: planeLayout.FirstTail);

            U32(
                output: plane,
                offset: 48,
                value: mips - planeLayout.FirstTail);

            for (var mipIndex = 0; mipIndex < planeLayout.Mips.Length; mipIndex++)
            {
                var mipLayout = planeLayout.Mips[mipIndex];
                var mip = plane + 56 + mipIndex * MipSize;
                var three = desc.Dimension == 4;
                var slice = (ulong)mipLayout.Pitch * mipLayout.Rows * planeLayout.Bytes;

                var sliceSize = mipLayout.InTail
                    ? planeLayout.Thick
                        ? planeLayout.Alignment / planeLayout.TileDepth
                        : slice
                    : slice * planeLayout.Samples;

                U64(
                    output: mip,
                    offset: 0,
                    value: sliceSize
                    * (three
                        ? mipLayout.DepthPitch
                        : 1U));

                U64(
                    output: mip,
                    offset: 8,
                    value: mipLayout.InTail
                        ? planeLayout.Thick
                            ? 0UL
                            : mipLayout.TailOffset
                        : mipLayout.Offset);

                U64(
                    output: mip,
                    offset: 16,
                    value: sliceSize);

                U32(
                    output: mip,
                    offset: 24,
                    value: mipLayout.Pitch * planeLayout.Block);

                U32(
                    output: mip,
                    offset: 28,
                    value: mipLayout.Pitch * planeLayout.Bytes);

                U32(
                    output: mip,
                    offset: 32,
                    value: mipLayout.InTail
                        ? 256U
                        : (uint)planeLayout.Alignment);

                U32(
                    output: mip,
                    offset: 36,
                    value: mipLayout.Pitch);

                U32(
                    output: mip,
                    offset: 40,
                    value: mipLayout.Rows);

                U32(
                    output: mip,
                    offset: 44,
                    value: three
                        ? mipLayout.DepthPitch
                        : desc.DepthOrArraySize);

                U32(
                    output: mip,
                    offset: 48,
                    value: mipLayout.Width);

                U32(
                    output: mip,
                    offset: 52,
                    value: mipLayout.Height);

                U32(
                    output: mip,
                    offset: 56,
                    value: (uint)Math.Max(
                        val1: 1UL,
                        val2: desc.Width >> mipIndex));

                U32(
                    output: mip,
                    offset: 60,
                    value: Math.Max(
                        val1: 1U,
                        val2: desc.Height >> mipIndex));

                U32(
                    output: mip,
                    offset: 64,
                    value: three
                        ? mipLayout.Depth
                        : desc.DepthOrArraySize);

                U32(
                    output: mip,
                    offset: 68,
                    value: planeLayout.Samples);

                U32(
                    output: mip,
                    offset: 72,
                    value: mipLayout.InTail
                        ? TailMode(mode: planeLayout.Mode)
                        : planeLayout.Mode);

                U32(
                    output: mip,
                    offset: 96,
                    value: planeLayout.TileDepth);

                U32(
                    output: mip,
                    offset: 100,
                    value: mipLayout.InTail
                        ? 1U
                        : 0U);

                U32(
                    output: mip,
                    offset: 104,
                    value: mipLayout.InTail && planeLayout.Thick
                        ? mipLayout.TailX | (mipLayout.TailY << 11)
                        : 0);
            }
        }

        return 0;
    }

    private static uint TailMode(
        uint mode)
    {
        return mode switch
        {
            2 or 6 or 10 or 18 or 22 or 26 => 2U,
            23 or 27 => 3U,
            24 => 24U,
            var _ => 1U
        };
    }

    private static ulong Address(
        TexturePlane planeLayout,
        TextureMip mipLayout,
        uint coordinateX,
        uint coordinateY,
        uint coordinateZ,
        uint[] xAddressPatterns,
        uint[] yAddressPatterns,
        uint[] zAddressPatterns)
    {
        var offset = coordinateZ / planeLayout.TileDepth * planeLayout.SliceSize + mipLayout.Offset;

        if (planeLayout.Mode == 0)
        {
            return offset + ((ulong)coordinateY * mipLayout.Pitch + coordinateX) * planeLayout.Bytes;
        }

        coordinateX += mipLayout.TailX;

        coordinateY += mipLayout.TailY;

        return offset
            + ((ulong)(coordinateY / planeLayout.TileHeight) * (mipLayout.Pitch / planeLayout.TileWidth)
                + coordinateX / planeLayout.TileWidth)
            * planeLayout.Alignment
            + (xAddressPatterns[coordinateX % planeLayout.TileWidth]
                | yAddressPatterns[coordinateY % planeLayout.TileHeight]
                | zAddressPatterns[coordinateZ % planeLayout.TileDepth]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong ElementOffset(
        NativeTextureComputer* self,
        uint plane,
        uint mip,
        ulong coordinateX,
        uint coordinateY,
        uint coordinateZ,
        uint sample,
        uint* bit)
    {
        if (bit != null)
        {
            *bit = 0;
        }

        var textureLayout = State(self: self);

        if (plane >= textureLayout.Planes.Length || sample != 0)
        {
            return 0;
        }

        var planeLayout = textureLayout.Planes[plane];

        if (mip >= planeLayout.Mips.Length || !planeLayout.Addressable)
        {
            return 0;
        }

        var mipLayout = planeLayout.Mips[mip];

        if (coordinateX >= mipLayout.Width
            || coordinateY >= mipLayout.Height
            || coordinateZ
            >= (textureLayout.Description.Dimension == 4
                ? mipLayout.Depth
                : planeLayout.Slices))
        {
            return 0;
        }

        try
        {
            var patterns = planeLayout.Patterns();

            var tiledOffset = Address(
                planeLayout: planeLayout,
                mipLayout: mipLayout,
                coordinateX: (uint)coordinateX,
                coordinateY: coordinateY,
                coordinateZ: coordinateZ,
                xAddressPatterns: patterns[0],
                yAddressPatterns: patterns[1],
                zAddressPatterns: patterns[2]);

            return tiledOffset <= planeLayout.Size && planeLayout.Bytes <= planeLayout.Size - tiledOffset
                ? planeLayout.Offset + tiledOffset
                : 0;
        }
        catch (OutOfMemoryException)
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CopyInto(
        NativeTextureComputer* self,
        byte* tiled,
        uint plane,
        uint subresource,
        byte* linear,
        uint row,
        uint depth)
    {
        return Copy(
            self: self,
            tiled: tiled,
            plane: plane,
            subresource: subresource,
            linear: linear,
            row: row,
            depth: depth,
            into: true);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CopyFrom(
        NativeTextureComputer* self,
        byte* linear,
        uint plane,
        uint subresource,
        uint sample,
        byte* tiled,
        uint row,
        uint depth)
    {
        return sample == 0
            ? Copy(
                self: self,
                tiled: tiled,
                plane: plane,
                subresource: subresource,
                linear: linear,
                row: row,
                depth: depth,
                into: false)
            : NotImplemented;
    }

    private static int Copy(
        NativeTextureComputer* self,
        byte* tiled,
        uint plane,
        uint subresource,
        byte* linear,
        uint row,
        uint depth,
        bool into)
    {
        var textureLayout = State(self: self);

        if (tiled == null || linear == null || plane >= textureLayout.Planes.Length)
        {
            return InvalidArgument;
        }

        var planeLayout = textureLayout.Planes[plane];

        if (!planeLayout.Addressable)
        {
            return NotImplemented;
        }

        var mipLayout = planeLayout.Mips[subresource % (uint)planeLayout.Mips.Length];
        var slice = subresource / (uint)planeLayout.Mips.Length;
        var three = textureLayout.Description.Dimension == 4;
        var bytes = (ulong)mipLayout.Width * planeLayout.Bytes;

        if ((three && slice != 0)
            || slice >= planeLayout.Slices
            || row < bytes
            || (mipLayout.Depth > 1 && depth < (ulong)(mipLayout.Height - 1) * row + bytes))
        {
            return InvalidArgument;
        }

        try
        {
            var patterns = planeLayout.Patterns();
            var xAddressPatterns = patterns[0];
            var yAddressPatterns = patterns[1];
            var zAddressPatterns = patterns[2];
            var runs = new List<(uint X, uint Length)>();
            var column = 0U;

            while (column < mipLayout.Width)
            {
                var tiledOffset = Address(
                    planeLayout: planeLayout,
                    mipLayout: mipLayout,
                    coordinateX: column,
                    coordinateY: 0,
                    coordinateZ: slice,
                    xAddressPatterns: xAddressPatterns,
                    yAddressPatterns: yAddressPatterns,
                    zAddressPatterns: zAddressPatterns);

                var run = planeLayout.Mode == 0
                    ? mipLayout.Width - column
                    : 1U;

                while (column + run < mipLayout.Width
                       && Address(
                           planeLayout: planeLayout,
                           mipLayout: mipLayout,
                           coordinateX: column + run,
                           coordinateY: 0,
                           coordinateZ: slice,
                           xAddressPatterns: xAddressPatterns,
                           yAddressPatterns: yAddressPatterns,
                           zAddressPatterns: zAddressPatterns)
                       == tiledOffset + (ulong)run * planeLayout.Bytes)
                {
                    run++;
                }

                runs.Add(item: (column, run));

                column += run;
            }

            // The contiguous column runs are independent of row and depth.
            for (var coordinateZ = 0U; coordinateZ < mipLayout.Depth; coordinateZ++)
            {
                for (var coordinateY = 0U; coordinateY < mipLayout.Height; coordinateY++)
                {
                    foreach ((var x, var run) in runs)
                    {
                        var tiledOffset = Address(
                            planeLayout: planeLayout,
                            mipLayout: mipLayout,
                            coordinateX: x,
                            coordinateY: coordinateY,
                            coordinateZ: slice + coordinateZ,
                            xAddressPatterns: xAddressPatterns,
                            yAddressPatterns: yAddressPatterns,
                            zAddressPatterns: zAddressPatterns);

                        var length = (ulong)run * planeLayout.Bytes;

                        if (tiledOffset > planeLayout.Size || length > planeLayout.Size - tiledOffset)
                        {
                            return InvalidArgument;
                        }

                        var tiledElement = tiled + checked((nint)(planeLayout.Offset + tiledOffset));

                        var linearElement = linear
                            + checked((nint)((ulong)coordinateZ * depth
                                + (ulong)coordinateY * row
                                + (ulong)x * planeLayout.Bytes));

                        Buffer.MemoryCopy(
                            source: into
                                ? linearElement
                                : tiledElement,
                            destination: into
                                ? tiledElement
                                : linearElement,
                            destinationSizeInBytes: length,
                            sourceBytesToCopy: length);
                    }
                }
            }

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        catch (OverflowException)
        {
            return InvalidArgument;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Tiling(
        NativeTextureComputer* self,
        uint* tiles,
        byte* packed,
        uint* shape,
        uint* count,
        uint first,
        byte* output)
    {
        var textureLayout = State(self: self);
        var planeLayout = textureLayout.Planes[0];

        const ulong tile = 65536;

        if (planeLayout.Alignment != tile)
        {
            return Failed;
        }

        if (textureLayout.Description.Dimension != 3 || planeLayout.Thick || planeLayout.Size / tile > uint.MaxValue)
        {
            return NotImplemented;
        }

        var standard = planeLayout.FirstTail;
        var tail = standard < planeLayout.Mips.Length;

        var tailTiles = standard == 0
            ? planeLayout.SliceSize / tile
            : tail
                ? planeLayout.Mips[standard - 1].Offset / tile
                : 0;

        if (tiles != null)
        {
            *tiles = (uint)(planeLayout.Size / tile);
        }

        if (packed != null)
        {
            new Span<byte>(
                pointer: packed,
                length: 12).Clear();

            packed[0] = (byte)standard;

            packed[1] = (byte)(planeLayout.Mips.Length - standard);

            U32(
                output: packed,
                offset: 4,
                value: (uint)tailTiles);
        }

        if (shape != null)
        {
            shape[0] = planeLayout.TileWidth * planeLayout.Block;

            shape[1] = planeLayout.TileHeight * planeLayout.Block;

            shape[2] = planeLayout.TileDepth;
        }

        if (count != null)
        {
            var available = standard
                * (tail
                    ? Math.Min(
                        val1: planeLayout.Slices,
                        val2: 2U)
                    : planeLayout.Slices);

            var wanted = Math.Min(
                val1: *count,
                val2: available > first
                    ? available - first
                    : 0);

            if (wanted != 0 && output == null)
            {
                return InvalidArgument;
            }

            for (var index = 0U; index < wanted; index++)
            {
                var slice = (first + index) / standard;
                var mipLayout = planeLayout.Mips[(first + index) % standard];
                var entry = output + 12 * index;

                new Span<byte>(
                    pointer: entry,
                    length: 12).Clear();

                if (!tail || slice == 0)
                {
                    U32(
                        output: entry,
                        offset: 0,
                        value: mipLayout.Pitch / planeLayout.TileWidth);

                    Unsafe.WriteUnaligned(
                        destination: entry + 4,
                        value: (ushort)(mipLayout.Rows / planeLayout.TileHeight));

                    Unsafe.WriteUnaligned(
                        destination: entry + 6,
                        value: (ushort)1);

                    U32(
                        output: entry,
                        offset: 8,
                        value: (uint)((slice * planeLayout.SliceSize + mipLayout.Offset) / tile));
                }
            }

            *count = wanted;
        }

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Unused(
        NativeTextureComputer* self)
    {
        return NotImplemented;
    }
}
