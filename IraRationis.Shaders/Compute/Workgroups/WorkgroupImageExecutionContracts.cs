// /*
//  * @file WorkgroupImageExecutionContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupImageExecutionContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WorkgroupImageExecutionContracts.cs
 * @description Checks image descriptor loads, mip reads, and failure atomicity in the workgroup reference.
 * @author Damon William
 * @date 2026-12-05
 */

using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupImageExecutionContracts
{
    private const int VectorRegisters = 7;

    private const int ImageTableRegister = 16;

    private const int ImageOffsetRegister = 104;

    private const int BufferTableRegister = 18;

    private const int ExecLowRegister = 126;

    private const uint ImageTable = 0x8000;

    private const uint ImageOffset = 0x20;

    private const uint RedTexel = 0x3F400000;

    private const uint LastDescriptorWord = 0xDA370803;

    internal static void Verify()
    {
        const uint loadImage = 0xF40C0208; // s_load_dwordx8 s[8:15], s[16:17], s104
        const uint imageOffset = (uint)ImageOffsetRegister << 25;
        const uint loadBuffer = 0xF4080009; // s_load_dwordx4 s[0:3], s[18:19], null
        const uint nullOffset = 0xFA000000;
        const uint queryMip = 0xF0381308;
        const uint queryOperands = 0x00020200;
        const uint loadMipExtended = 0xF004110A;
        const uint loadOperands = 0x00020405;
        const uint mipAndY = 0x00000001;
        const uint store = 0xE0700000;
        const uint storeWidth = 0x80000200;
        const uint storeHeight = 0x80000300;
        const uint storeTexel = 0x80000400;
        const uint storeDescriptorWord = 0x80000600;
        const uint moveLastWord = 0x7E0C020F; // v_mov_b32 v6, s15

        uint[] code =
        [
            loadBuffer, nullOffset,
            store, storeWidth,
            loadImage, imageOffset,
            queryMip, queryOperands,
            loadMipExtended, loadOperands, mipAndY,
            moveLastWord,
            store, storeWidth,
            store | sizeof(uint), storeHeight,
            store | (2 * sizeof(uint)), storeTexel,
            store | (3 * sizeof(uint)), storeDescriptorWord,
            0xBF810000
        ];

        var program = NativeBufferWorkgroupProgram.Compile(
            code: MemoryMarshal.AsBytes(span: code.AsSpan()),
            vectorRegisters: VectorRegisters,
            localBytes: 0,
            waveCount: 1);

        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 4 * sizeof(uint),
                    NativeStride: 1,
                    Writable: true)
            ]);

        var image = new NativeWorkgroupImage(
            width: 4,
            height: 2,
            mips: [new uint[8], new uint[] { 0, RedTexel }]);

        uint[] descriptor = [0x81300000, 0x40010000, 3, 4, 5, 6, 7, LastDescriptorWord];

        var images = new NativeWorkgroupImageTable(
            bindings:
            [
                new NativeWorkgroupImageBinding(
                    Address: ImageTable + ImageOffset,
                    Descriptor: descriptor,
                    Image: image)
            ]);

        descriptor[^1] ^= uint.MaxValue;
        var registers = new uint[program.RegisterWords];
        registers[ImageTableRegister] = ImageTable;
        registers[ImageOffsetRegister] = ImageOffset;
        registers[BufferTableRegister] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
        registers[ExecLowRegister] = 1;
        registers[VectorWord(register: 0)] = 1;
        registers[VectorWord(register: 5)] = 1;
        registers[VectorWord(register: 5) + 1] = uint.MaxValue;
        uint[] output = [91, 92, 93, 94];
        ulong[] written = [0];

        program.Execute(
            arena: arena,
            words: output,
            written: written,
            initialRegisters: registers,
            images: images);

        if (!output
                .AsSpan()
                .SequenceEqual(other: [2U, 1U, RedTexel, LastDescriptorWord])
            || written[0] != 0b1111)
        {
            throw new InvalidOperationException(
                message: "Heap-indexed image loads did not return exact mip values and descriptor words.");
        }

        registers[ImageOffsetRegister] += sizeof(uint);

        Reject(
            execute: () => program.Execute(
                arena: arena,
                words: output,
                written: written,
                initialRegisters: registers,
                images: images));

        registers[ImageOffsetRegister] = ImageOffset;

        registers[VectorWord(register: 5)] = 2;

        Reject(
            execute: () => program.Execute(
                arena: arena,
                words: output,
                written: written,
                initialRegisters: registers,
                images: images));

        if (!output
                .AsSpan()
                .SequenceEqual(other: [2U, 1U, RedTexel, LastDescriptorWord])
            || written[0] != 0b1111)
        {
            throw new InvalidOperationException(message: "A refused heap index or coordinate leaked a prior write.");
        }

        var overlapping = new NativeWorkgroupImageTable(
            bindings:
            [
                new NativeWorkgroupImageBinding(
                    Address: NativeBufferWorkgroupProgram.DescriptorTableAddress,
                    Descriptor: descriptor,
                    Image: image)
            ]);

        Reject(
            execute: () => program.Execute(
                arena: arena,
                words: output,
                written: written,
                initialRegisters: registers,
                images: overlapping));

        Reject(
            execute: () => program.Execute(
                arena: arena,
                words: output,
                written: written,
                initialRegisters: registers));

        Console.WriteLine(value: "DGTE heap-indexed image descriptor and mip execution passed (CPU reference only).");
    }

    private static int VectorWord(
        int register)
    {
        return NativeBufferWorkgroupProgram.ScalarWordsPerWave + register * NativeBufferWorkgroupProgram.LanesPerWave;
    }

    private static void Reject(
        Action execute)
    {
        try
        {
            execute();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Unproved workgroup image access was admitted.");
    }
}
