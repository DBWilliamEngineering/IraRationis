// /*
//  * @file TlsRedirector.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Threads\TlsRedirector.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Loader.Memory;
using IraRationis.PE.Parsing;

namespace IraRationis.Loader.Threads;

public static unsafe class TlsRedirector
{
    private const int LoadLength = 9;

    private const int ThunkSize = 32;

    private const uint ExecutableSection = 0x20000000;

    internal static int Redirect(
        nuint address,
        PeImage info)
    {
        if (info.Tls is not { } tls)
        {
            return 0;
        }

        if ((ulong)tls.DirectoryRva + 24 > info.SizeOfImage)
        {
            throw new InvalidDataException(message: "TLS directory exceeds image.");
        }

        var indexAddress = *(nuint*)(address + tls.DirectoryRva + 16);

        if (indexAddress < address || indexAddress - address + 4 > info.SizeOfImage)
        {
            throw new InvalidDataException(message: "TLS index pointer exceeds image.");
        }

        var index = *(uint*)indexAddress;

        if (index == 0)
        {
            return 0;
        }

        var page = AllocateNear(
            address: address,
            size: info.SizeOfImage);

        var code = new Span<byte>(
            pointer: (void*)page,
            length: 4096);

        code.Fill(value: 0xCC);

        for (var register = 0; register < 16; register++)
        {
            EmitRegisterThunk(
                code: code.Slice(
                    start: register * ThunkSize,
                    length: ThunkSize),
                register: register,
                index: index);
        }

        ExecutableMemory.Seal(
            address: page,
            size: 4096);

        var patched = 0;

        foreach (var section in info.Sections)
        {
            if ((section.Characteristics & ExecutableSection) == 0 || section.VirtualSize == 0)
            {
                continue;
            }

            if ((ulong)section.Rva + section.VirtualSize > info.SizeOfImage)
            {
                throw new InvalidDataException(message: "Executable section exceeds image.");
            }

            var start = address + section.Rva;

            var bytes = new ReadOnlySpan<byte>(
                pointer: (void*)start,
                length: checked((int)section.VirtualSize)).ToArray();

            var count = PatchLoads(
                code: bytes,
                address: start,
                thunks: (nuint)page);

            if (count <= 0)
            {
                continue;
            }

            ExecutableMemory.Write(
                address: (nint)start,
                data: bytes,
                executable: true);

            patched += count;
        }

        ExecutableMemory.Write(
            address: (nint)indexAddress,
            data: new byte[4],
            executable: false);

        return patched;
    }

    public static int PatchLoads(
        Span<byte> code,
        nuint address,
        nuint thunks)
    {
        var count = 0;
        var offset = 0;

        while (offset <= code.Length - LoadLength)
        {
            var instruction = code.Slice(
                start: offset,
                length: LoadLength);

            var rex = instruction[index: 1];
            var register = ((instruction[index: 3] >> 3) & 7) | ((rex & 4) << 1);

            if (instruction[index: 0] == 0x65
                && rex is 0x48 or 0x4C
                && instruction[index: 2] == 0x8B
                && (instruction[index: 3] & 0xC7) == 4
                && instruction[index: 4] == 0x25
                && instruction[index: 5] == 0x58
                && instruction[index: 6] == 0
                && instruction[index: 7] == 0
                && instruction[index: 8] == 0
                && register != 4)
            {
                var relative = checked((long)thunks + register * ThunkSize - ((long)address + offset + 5));

                instruction[index: 0] = 0xE8;

                BinaryPrimitives.WriteInt32LittleEndian(
                    destination: instruction[1..],
                    value: checked((int)relative));

                instruction[index: 5] = 0x0F;

                instruction[index: 6] = 0x1F;

                instruction[index: 7] = 0x40;

                instruction[index: 8] = 0;

                count++;

                offset += LoadLength;
            }
            else
            {
                offset++;
            }
        }

        return count;
    }

    private static void EmitRegisterThunk(
        Span<byte> code,
        int register,
        uint index)
    {
        var high = register >> 3;
        var low = register & 7;
        var load = new byte[] { 0x65, (byte)(0x48 | (high << 2)), 0x8B, (byte)((low << 3) | 4), 0x25, 0x58, 0, 0, 0 };

        load.CopyTo(destination: code);

        code[index: 9] = (byte)(0x48 | (high << 2) | high);

        code[index: 10] = 0x8D;

        code[index: 11] = (byte)(0x80 | (low << 3) | low);

        var cursor = 12;

        if (low == 4)
        {
            code[index: cursor++] = 0x24;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: code[cursor..],
            value: checked(index * 8));

        code[index: cursor + 4] = 0xC3;
    }

    private static nint AllocateNear(
        nuint address,
        uint size)
    {
        var granule = (nuint)0x10000;

        if (size >= 1U << 30)
        {
            throw new InvalidDataException(message: "Image too large for relative TLS calls.");
        }

        var above = (address + size + granule - 1) & ~(granule - 1);

        for (var index = 0; index < 16384; index++)
        {
            var delta = (nuint)(index + 1) * granule;

            if (address > delta)
            {
                var below = WindowsNative.VirtualAlloc(
                    address: (nint)(address - delta),
                    size: 4096,
                    type: WindowsNative.CommitReserve,
                    protection: WindowsNative.ReadWrite);

                if (below != 0)
                {
                    return below;
                }
            }

            var page = WindowsNative.VirtualAlloc(
                address: (nint)(above + (nuint)index * granule),
                size: 4096,
                type: WindowsNative.CommitReserve,
                protection: WindowsNative.ReadWrite);

            if (page != 0)
            {
                return page;
            }
        }

        throw new InvalidOperationException(message: "No free page near image for TLS thunks.");
    }
}
