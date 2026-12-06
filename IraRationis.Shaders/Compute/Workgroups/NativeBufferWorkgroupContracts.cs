// /*
//  * @file NativeBufferWorkgroupContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\NativeBufferWorkgroupContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class NativeBufferWorkgroupContracts
{
    private const uint LoadFirstView = 0xF4080004;

    private const uint LoadSecondView = 0xF4080104;

    private const uint NullOffset = 0xFA000000;

    private const uint DynamicOffsetS10 = 0x14000000;

    private const uint EndProgram = 0xBF810000;

    internal static void Verify()
    {
        VerifyArena();
        VerifyScalar();
        VerifyAliasedTransfer();
        VerifySparseDescriptorTables();
        VerifyAtomics();
        VerifyDpp();
        VerifyLaneWrite();
        VerifyTransaction();
        WorkgroupProgramCounterContracts.Verify();
        Console.WriteLine(value: "DGTE resource-backed integer workgroup contracts passed (CPU reference only).");
    }

    private static void VerifyArena()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 182452224,
                    NativeStride: 1,
                    Writable: false),
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 182452224,
                    NativeStride: 1,
                    Writable: true),
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0x2A0000,
                    LengthBytes: 524288,
                    NativeStride: 16,
                    Writable: true),
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0x100,
                    LengthBytes: 32,
                    NativeStride: 32,
                    Writable: true),
                new NativeBufferRegion(
                    BackingIdentity: 2,
                    OffsetBytes: 0,
                    LengthBytes: 64,
                    NativeStride: 4,
                    Writable: false)
            ]);

        Require(
            condition: arena.Segments.Length == 2
            && arena.WordCount == (182452224 + 64) / 4
            && arena.Bindings[index: 0].Start == arena.Bindings[index: 1].Start
            && !arena.Bindings[index: 0].Writable
            && arena.Bindings[index: 1].Writable,
            message: "Alias union duplicated storage or changed per-view rights.");

        Reject(
            operation: () => NativeBufferArena.Create(
                views:
                [
                    new NativeBufferRegion(
                        BackingIdentity: 1,
                        OffsetBytes: ulong.MaxValue - 3,
                        LengthBytes: 8,
                        NativeStride: 4,
                        Writable: true)
                ]));

        Reject(
            operation: () => NativeBufferArena.Create(
                views:
                [
                    new NativeBufferRegion(
                        BackingIdentity: 1,
                        OffsetBytes: 0,
                        LengthBytes: 64,
                        NativeStride: 4,
                        Writable: false),
                    new NativeBufferRegion(
                        BackingIdentity: 2,
                        OffsetBytes: 0,
                        LengthBytes: 64,
                        NativeStride: 4,
                        Writable: false)
                ],
                maximumBytes: 64));
    }

    private static void VerifyScalar()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 4,
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, 0xBF8C0000,
                0xB00CFFFF, 0x800C810C, 0x820D8080, 0x7E02020D,
                0xE0700000, 0x80000100, 0xBF8C0000, EndProgram
            ],
            vgprs: 2,
            waves: 1);

        var seed = Seed(
            program: program,
            vgprs: 2,
            waves: 1,
            active: 1);

        uint[] words = [42];
        var dirty = new ulong[1];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        Require(
            condition: words[0] == 1 && dirty[0] == 1,
            message: "Scalar carry chain lost SCC or sign extension.");
    }

    private static void VerifyAliasedTransfer()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 16,
                    NativeStride: 1,
                    Writable: false),
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 8,
                    LengthBytes: 16,
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, LoadSecondView, DynamicOffsetS10, 0xBF8C0000,
                0xF4280200, NullOffset, // s_buffer_load_dwordx4 s[8:11], s[0:3], null
                0xE0381000, 0x80000100, // buffer_load_dwordx4 v[1:4], v0, s[0:3], 0 offen
                0xBF8C0000, 0xE0781000, 0x80010100, 0xBF8C0000, EndProgram
            ],
            vgprs: 5,
            waves: 1);

        var seed = Seed(
            program: program,
            vgprs: 5,
            waves: 1,
            active: 1);

        uint[] words = [11, 22, 33, 44, 55, 66];
        var dirty = new ulong[1];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        Require(
            condition: words
                .AsSpan()
                .SequenceEqual(other: [11U, 22U, 11U, 22U, 33U, 44U])
            && dirty[0] == 0x3c,
            message: "Aliased scalar/vector memory transfer did not preserve one storage image.");
    }

    private static void VerifyAtomics()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 4,
                    NativeStride: 1,
                    Writable: true),
                new NativeBufferRegion(
                    BackingIdentity: 2,
                    OffsetBytes: 0,
                    LengthBytes: 512,
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, LoadSecondView, DynamicOffsetS10, 0xBF8C0000,
                0x7E020281, // v_mov_b32 v1, 1
                0xE0C84000, 0x80000100, // buffer_atomic_add v1, off, s[0:3], 0 glc
                0xBF8C0000, 0xE0701000, 0x80010100, // buffer_store_dword v1, v0, s[4:7], 0 offen
                0xBF8C0000, 0xBF8A0000, EndProgram
            ],
            vgprs: 2,
            waves: 2);

        var seed = Seed(
            program: program,
            vgprs: 2,
            waves: 2,
            active: ulong.MaxValue);

        var words = new uint[arena.WordCount];
        var dirty = new ulong[arena.WriteMaskCount];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        Require(
            condition: words[0] == 128 && dirty[0] == ulong.MaxValue && dirty[^1] == 1,
            message: "Atomic counter, barrier or write mask differs from deterministic reference.");

        for (var lane = 0; lane < 128; lane++)
        {
            Require(
                condition: words[lane + 1] == (uint)lane,
                message: "Returned atomic value differs from reference schedule.");
        }
    }

    private static void VerifySparseDescriptorTables()
    {
        const uint firstTableLow = 0x10000;
        const uint firstTableHigh = 1;
        const ulong firstTable = ((ulong)firstTableHigh << 32) | firstTableLow;
        const uint secondTable = 0x8000;
        const uint readOffset = 2752;
        const uint writeOffset = 32;
        const uint loadSecondTableView = 0xF4080105;

        ReadOnlySpan<NativeBufferRegion> regions =
        [
            new(
                BackingIdentity: 1,
                OffsetBytes: 0,
                LengthBytes: 16,
                NativeStride: 1,
                Writable: false),
            new(
                BackingIdentity: 1,
                OffsetBytes: 8,
                LengthBytes: 16,
                NativeStride: 1,
                Writable: true)
        ];

        var arena = NativeBufferArena.Create(
            views: regions,
            descriptors:
            [
                new NativeBufferDescriptor(
                    TableAddress: firstTable,
                    ByteOffset: readOffset,
                    ViewIndex: 0),
                new NativeBufferDescriptor(
                    TableAddress: secondTable,
                    ByteOffset: writeOffset,
                    ViewIndex: 1)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset | readOffset, loadSecondTableView, NullOffset | writeOffset,
                0xE0381000, 0x80000100, 0xE0781000, 0x80010100,
                0xF4200200, NullOffset | 8, // Read through the first alias after writing through the second.
                0x7E020208, 0xE070000C, 0x80010100, EndProgram
            ],
            vgprs: 5,
            waves: 1);

        var seed = Seed(
            program: program,
            vgprs: 5,
            waves: 1,
            active: 1);

        seed[8] = firstTableLow;
        seed[9] = firstTableHigh;
        seed[10] = secondTable;

        uint[] words = [11, 22, 33, 44, 55, 66];
        var dirty = new ulong[arena.WriteMaskCount];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        Require(
            condition: words
                .AsSpan()
                .SequenceEqual(other: [11U, 22U, 11U, 22U, 33U, 11U])
            && dirty[0] == 0x3c,
            message: "Sparse table locations lost aliasing or touched bytes outside the write view.");

        var rejected = NativeBufferArena.Create(
            views: regions,
            descriptors:
            [
                new NativeBufferDescriptor(
                    TableAddress: firstTable,
                    ByteOffset: readOffset,
                    ViewIndex: 0),
                new NativeBufferDescriptor(
                    TableAddress: secondTable,
                    ByteOffset: writeOffset + sizeof(uint),
                    ViewIndex: 1)
            ]);

        var original = (uint[])words.Clone();

        Reject(
            operation: () => program.Execute(
                arena: rejected,
                words: words,
                written: dirty,
                initialRegisters: seed));

        Require(
            condition: words
                .AsSpan()
                .SequenceEqual(other: original)
            && dirty[0] == 0x3c,
            message: "A missing descriptor location changed staged output.");

        Reject(
            operation: () => NativeBufferArena.Create(
                views:
                [
                    new NativeBufferRegion(
                        BackingIdentity: 1,
                        OffsetBytes: 0,
                        LengthBytes: 16,
                        NativeStride: 1,
                        Writable: true)
                ],
                descriptors:
                [
                    new NativeBufferDescriptor(
                        TableAddress: firstTable,
                        ByteOffset: readOffset,
                        ViewIndex: 0),
                    new NativeBufferDescriptor(
                        TableAddress: firstTable + readOffset,
                        ByteOffset: 0,
                        ViewIndex: 0)
                ]));

        Reject(
            operation: () => NativeBufferArena.Create(
                views:
                [
                    new NativeBufferRegion(
                        BackingIdentity: 1,
                        OffsetBytes: 0,
                        LengthBytes: 16,
                        NativeStride: 1,
                        Writable: true)
                ],
                descriptors:
                [
                    new NativeBufferDescriptor(
                        TableAddress: ulong.MaxValue - 3,
                        ByteOffset: sizeof(uint),
                        ViewIndex: 0)
                ]));
    }

    private static void VerifyDpp()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 256,
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, 0xBF8C0000, 0x4A0202E9, 0xDE54C101,
                0x4A0202FA, 0xFF091101, 0xE0701000, 0x80000100, 0xBF8C0000, EndProgram
            ],
            vgprs: 2,
            waves: 1);

        var seed = Seed(
            program: program,
            vgprs: 2,
            waves: 1,
            active: ulong.MaxValue);

        var words = new uint[64];
        var dirty = new ulong[1];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        for (var lane = 0; lane < 64; lane++)
        {
            var pair = (uint)(lane + 1 + (lane ^ 1) + 1);

            var previous = lane % 16 == 0
                ? 0U
                : (uint)(lane + ((lane - 1) ^ 1) + 1);

            Require(
                condition: words[lane] == pair + previous,
                message: "DPP reduction must snapshot all source lanes.");
        }

        var sparse = Seed(
            program: program,
            vgprs: 2,
            waves: 1,
            active: 1);

        Array.Fill(
            array: words,
            value: 0xDEADBEEFU);

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: sparse);

        Require(
            condition: words[0] == 1 && words[1] == 0xDEADBEEFU && dirty[0] == 1,
            message: "Inactive source must yield zero, and inactive destination must not publish.");
    }

    private static void VerifyLaneWrite()
    {
        const uint writeLane = 0xD7610001;
        const uint inlineLaneZeroAndS11 = 0x0001000B;
        const uint laneS12AndS13 = 0x0000180D;
        const uint setExecFromS14 = 0xBEFE040E;
        const uint storeVector = 0xE0701000;
        const uint storeVectorOperands = 0x80000100;

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, writeLane, inlineLaneZeroAndS11,
                writeLane, laneS12AndS13, setExecFromS14, storeVector, storeVectorOperands, EndProgram
            ],
            vgprs: 2,
            waves: 1);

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

        var seed = Seed(
            program: program,
            vgprs: 2,
            waves: 1,
            active: 0);

        seed[11] = 11;
        seed[12] = 67;
        seed[13] = 77;
        seed[14] = 0b1001;
        uint[] words = [1, 2, 3, 4];
        var dirty = new ulong[1];

        program.Execute(
            arena: arena,
            words: words,
            written: dirty,
            initialRegisters: seed);

        Require(
            condition: words
                .AsSpan()
                .SequenceEqual(other: [11U, 2U, 3U, 77U])
            && dirty[0] == 0b1001,
            message: "V_WRITELANE must select one lane modulo wave size and ignore entry EXEC.");
    }

    private static void VerifyTransaction()
    {
        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 4,
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = Compile(
            words:
            [
                LoadFirstView, NullOffset, 0xBF8C0000, 0xE0700000, 0x80000100,
                0xE0700004, 0x80000100, EndProgram
            ],
            vgprs: 2,
            waves: 1);

        var seed = Seed(
            program: program,
            vgprs: 2,
            waves: 1,
            active: 1);

        uint[] words = [42];
        ulong[] dirty = [0x55];

        Reject(
            operation: () => program.Execute(
                arena: arena,
                words: words,
                written: dirty,
                initialRegisters: seed));

        Require(
            condition: words[0] == 42 && dirty[0] == 0x55,
            message: "Failed workgroup leaked partial writes.");
    }

    private static NativeBufferWorkgroupProgram Compile(
        uint[] words,
        int vgprs,
        int waves)
    {
        return NativeBufferWorkgroupProgram.Compile(
            code: MemoryMarshal.AsBytes(span: words.AsSpan()),
            vectorRegisters: vgprs,
            localBytes: 0,
            waveCount: waves);
    }

    private static uint[] Seed(
        NativeBufferWorkgroupProgram program,
        int vgprs,
        int waves,
        ulong active)
    {
        var seed = new uint[program.RegisterWords];
        var waveWords = 128 + vgprs * 64;

        for (var wave = 0; wave < waves; wave++)
        {
            var registers = seed.AsSpan(
                start: wave * waveWords,
                length: waveWords);

            registers[index: 8] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
            registers[index: 10] = NativeBufferWorkgroupProgram.DescriptorTableStride;
            registers[index: 126] = unchecked((uint)active);
            registers[index: 127] = (uint)(active >> 32);

            for (var lane = 0; lane < 64; lane++)
            {
                registers[index: 128 + lane] = (uint)((wave * 64 + lane) * 4);
                registers[index: 192 + lane] = (uint)(lane + 1);
            }
        }

        return seed;
    }

    private static void Reject(
        Action operation)
    {
        try
        {
            operation();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Invalid workgroup operation was accepted.");
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
