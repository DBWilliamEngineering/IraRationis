// SPDX-License-Identifier: GPL-3.0-or-later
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
        Console.WriteLine("DGTE resource-backed integer workgroup contracts passed (CPU reference only).");
    }

    private static void VerifyArena()
    {
        var arena = NativeBufferArena.Create([
            new(1, 0, 182452224, 1, false), new(1, 0, 182452224, 1, true),
            new(1, 0x2A0000, 524288, 16, true), new(1, 0x100, 32, 32, true),
            new(2, 0, 64, 4, false)]);
        Require(arena.Segments.Length == 2 && arena.WordCount == (182452224 + 64) / 4 &&
                arena.Bindings[0].Start == arena.Bindings[1].Start &&
                !arena.Bindings[0].Writable && arena.Bindings[1].Writable,
            "Alias union duplicated storage or changed per-view rights.");
        Reject(() => NativeBufferArena.Create([new(1, ulong.MaxValue - 3, 8, 4, true)]));
        Reject(() => NativeBufferArena.Create([new(1, 0, 64, 4, false), new(2, 0, 64, 4, false)], 64));
    }

    private static void VerifyScalar()
    {
        var arena = NativeBufferArena.Create([new(1, 0, 4, 1, true)]);
        var program = Compile([LoadFirstView, NullOffset, 0xBF8C0000,
            0xB00CFFFF, 0x800C810C, 0x820D8080, 0x7E02020D,
            0xE0700000, 0x80000100, 0xBF8C0000, EndProgram], 2, 1);
        var seed = Seed(program, 2, 1, 1);
        uint[] words = [42];
        var dirty = new ulong[1];
        program.Execute(arena, words, dirty, seed);
        Require(words[0] == 1 && dirty[0] == 1, "Scalar carry chain lost SCC or sign extension.");
    }

    private static void VerifyAliasedTransfer()
    {
        var arena = NativeBufferArena.Create([new(1, 0, 16, 1, false), new(1, 8, 16, 1, true)]);
        var program = Compile([LoadFirstView, NullOffset, LoadSecondView, DynamicOffsetS10, 0xBF8C0000,
            0xF4280200, NullOffset, // s_buffer_load_dwordx4 s[8:11], s[0:3], null
            0xE0381000, 0x80000100, // buffer_load_dwordx4 v[1:4], v0, s[0:3], 0 offen
            0xBF8C0000, 0xE0781000, 0x80010100, 0xBF8C0000, EndProgram], 5, 1);
        var seed = Seed(program, 5, 1, 1);
        uint[] words = [11, 22, 33, 44, 55, 66];
        var dirty = new ulong[1];
        program.Execute(arena, words, dirty, seed);
        Require(words.AsSpan().SequenceEqual([11U, 22U, 11U, 22U, 33U, 44U]) && dirty[0] == 0x3c,
            "Aliased scalar/vector memory transfer did not preserve one storage image.");
    }

    private static void VerifyAtomics()
    {
        var arena = NativeBufferArena.Create([new(1, 0, 4, 1, true), new(2, 0, 512, 1, true)]);
        var program = Compile([LoadFirstView, NullOffset, LoadSecondView, DynamicOffsetS10, 0xBF8C0000,
            0x7E020281, // v_mov_b32 v1, 1
            0xE0C84000, 0x80000100, // buffer_atomic_add v1, off, s[0:3], 0 glc
            0xBF8C0000, 0xE0701000, 0x80010100, // buffer_store_dword v1, v0, s[4:7], 0 offen
            0xBF8C0000, 0xBF8A0000, EndProgram], 2, 2);
        var seed = Seed(program, 2, 2, ulong.MaxValue);
        var words = new uint[arena.WordCount];
        var dirty = new ulong[arena.WriteMaskCount];
        program.Execute(arena, words, dirty, seed);
        Require(words[0] == 128 && dirty[0] == ulong.MaxValue && dirty[^1] == 1,
            "Atomic counter, barrier or write mask differs from deterministic reference.");
        for (var lane = 0; lane < 128; lane++)
        {
            Require(words[lane + 1] == (uint)lane, "Returned atomic value differs from reference schedule.");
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
        ReadOnlySpan<NativeBufferRegion> regions = [new(1, 0, 16, 1, false), new(1, 8, 16, 1, true)];
        var arena = NativeBufferArena.Create(regions, [new(firstTable, readOffset, 0), new(secondTable, writeOffset, 1)]);
        var program = Compile([LoadFirstView, NullOffset | readOffset, loadSecondTableView, NullOffset | writeOffset,
            0xE0381000, 0x80000100, 0xE0781000, 0x80010100,
            0xF4200200, NullOffset | 8, // Read through the first alias after writing through the second.
            0x7E020208, 0xE070000C, 0x80010100, EndProgram], 5, 1);
        var seed = Seed(program, 5, 1, 1);
        seed[8] = firstTableLow;
        seed[9] = firstTableHigh;
        seed[10] = secondTable;

        uint[] words = [11, 22, 33, 44, 55, 66];
        var dirty = new ulong[arena.WriteMaskCount];
        program.Execute(arena, words, dirty, seed);

        Require(words.AsSpan().SequenceEqual([11U, 22U, 11U, 22U, 33U, 11U]) && dirty[0] == 0x3c,
            "Sparse table locations lost aliasing or touched bytes outside the write view.");

        var rejected = NativeBufferArena.Create(regions, [new(firstTable, readOffset, 0),
            new(secondTable, writeOffset + sizeof(uint), 1)]);
        var original = (uint[])words.Clone();
        Reject(() => program.Execute(rejected, words, dirty, seed));
        Require(words.AsSpan().SequenceEqual(original) && dirty[0] == 0x3c,
            "A missing descriptor location changed staged output.");

        Reject(() => NativeBufferArena.Create([new(1, 0, 16, 1, true)],
            [new(firstTable, readOffset, 0), new(firstTable + readOffset, 0, 0)]));
        Reject(() => NativeBufferArena.Create([new(1, 0, 16, 1, true)],
            [new(ulong.MaxValue - 3, sizeof(uint), 0)]));
    }

    private static void VerifyDpp()
    {
        var arena = NativeBufferArena.Create([new(1, 0, 256, 1, true)]);
        var program = Compile([LoadFirstView, NullOffset, 0xBF8C0000, 0x4A0202E9, 0xDE54C101,
            0x4A0202FA, 0xFF091101, 0xE0701000, 0x80000100, 0xBF8C0000, EndProgram], 2, 1);
        var seed = Seed(program, 2, 1, ulong.MaxValue);
        var words = new uint[64];
        var dirty = new ulong[1];
        program.Execute(arena, words, dirty, seed);
        for (var lane = 0; lane < 64; lane++)
        {
            var pair = (uint)(lane + 1 + (lane ^ 1) + 1);
            var previous = lane % 16 == 0 ? 0U : (uint)(lane + ((lane - 1) ^ 1) + 1);
            Require(words[lane] == pair + previous, "DPP reduction must snapshot all source lanes.");
        }

        var sparse = Seed(program, 2, 1, 1);
        Array.Fill(words, 0xDEADBEEFU);
        program.Execute(arena, words, dirty, sparse);
        Require(words[0] == 1 && words[1] == 0xDEADBEEFU && dirty[0] == 1,
            "Inactive source must yield zero, and inactive destination must not publish.");
    }

    private static void VerifyLaneWrite()
    {
        const uint writeLane = 0xD7610001;
        const uint inlineLaneZeroAndS11 = 0x0001000B;
        const uint laneS12AndS13 = 0x0000180D;
        const uint setExecFromS14 = 0xBEFE040E;
        const uint storeVector = 0xE0701000;
        const uint storeVectorOperands = 0x80000100;
        var program = Compile([LoadFirstView, NullOffset, writeLane, inlineLaneZeroAndS11,
            writeLane, laneS12AndS13, setExecFromS14, storeVector, storeVectorOperands, EndProgram], 2, 1);
        var arena = NativeBufferArena.Create([new(1, 0, 4 * sizeof(uint), 1, true)]);
        var seed = Seed(program, 2, 1, 0);
        seed[11] = 11;
        seed[12] = 67;
        seed[13] = 77;
        seed[14] = 0b1001;
        uint[] words = [1, 2, 3, 4];
        var dirty = new ulong[1];

        program.Execute(arena, words, dirty, seed);

        Require(words.AsSpan().SequenceEqual([11U, 2U, 3U, 77U]) && dirty[0] == 0b1001,
            "V_WRITELANE must select one lane modulo wave size and ignore entry EXEC.");
    }

    private static void VerifyTransaction()
    {
        var arena = NativeBufferArena.Create([new(1, 0, 4, 1, true)]);
        var program = Compile([LoadFirstView, NullOffset, 0xBF8C0000, 0xE0700000, 0x80000100,
            0xE0700004, 0x80000100, EndProgram], 2, 1);
        var seed = Seed(program, 2, 1, 1);
        uint[] words = [42];
        ulong[] dirty = [0x55];
        Reject(() => program.Execute(arena, words, dirty, seed));
        Require(words[0] == 42 && dirty[0] == 0x55, "Failed workgroup leaked partial writes.");
    }

    private static NativeBufferWorkgroupProgram Compile(uint[] words, int vgprs, int waves)
    {
        return NativeBufferWorkgroupProgram.Compile(MemoryMarshal.AsBytes(words.AsSpan()), vgprs, 0, waves);
    }

    private static uint[] Seed(NativeBufferWorkgroupProgram program, int vgprs, int waves, ulong active)
    {
        var seed = new uint[program.RegisterWords];
        var waveWords = 128 + vgprs * 64;
        for (var wave = 0; wave < waves; wave++)
        {
            var registers = seed.AsSpan(wave * waveWords, waveWords);
            registers[8] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
            registers[10] = NativeBufferWorkgroupProgram.DescriptorTableStride;
            registers[126] = unchecked((uint)active);
            registers[127] = (uint)(active >> 32);
            for (var lane = 0; lane < 64; lane++)
            {
                registers[128 + lane] = (uint)((wave * 64 + lane) * 4);
                registers[192 + lane] = (uint)(lane + 1);
            }
        }

        return seed;
    }

    private static void Reject(Action operation)
    {
        try
        {
            operation();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid workgroup operation was accepted.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
