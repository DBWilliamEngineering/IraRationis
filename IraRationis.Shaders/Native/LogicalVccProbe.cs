// /*
//  * @file LogicalVccProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\LogicalVccProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file LogicalVccProbe.cs
 * @description Authored inputs and independent expected outputs for logical wave masks.
 * @author Damon William
 * @date 2026-12-04
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Native;

public static class LogicalVccProbe
{
    public const int VectorRegisters = 5;

    private const uint End = 0xbf810000;

    private const uint Canary = 0xa5b6c7d8;

    public static byte[] Code(
        bool wave64)
    {
        // All programs are authored test fixtures, not captured guest code.
        uint[] words =
        [
            0x7d840300, // v_cmp_eq_u32 vcc, v0, v1
            0xbe80036a, // s_mov_b32 s0, vcc_lo
            wave64
                ? 0xbe81036bU
                : 0xbe810380U, // s_mov_b32 s1, vcc_hi or 0
            0x02040287, // v_cndmask_b32 v2, 7, v1, vcc
            0xd4c10002, 0x00020300, // v_cmp_lt_u32 s[2:3]/s2, v0, v1
            0xd5010003, 0x000a0300, // v_cndmask_b32 v3, v0, v1, s[2:3]/s2
            wave64
                ? 0x87ea6a7eU
                : 0x876a6a7eU, // s_and_b64/b32 vcc, exec, vcc
            0x7daa0300, // v_cmpx_ne_u32 v0, v1
            0x7e080289, // v_mov_b32 v4, 9 (active unequal lanes)
            0xbf860001, // s_cbranch_vccz +1; VCC survives CMPX
            0xbe840381, // s_mov_b32 s4, 1
            End
        ];

        var code = new byte[words.Length * sizeof(uint)];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: code.AsSpan(start: index * sizeof(uint)),
                value: words[index]);
        }

        return code;
    }

    public static uint[] Input(
        bool wave64,
        bool equality)
    {
        var lanes = wave64
            ? 64
            : 32;

        var input = new uint[WaveRegisterCompiler.InputHeaderWords + lanes * VectorRegisters];
        input[102] = 1;

        for (var lane = 0; lane < lanes; lane++)
        {
            if (lane % 5 != 0)
            {
                input[103 + (lane >> 5)] |= 1U << (lane & 31);
            }

            var start = WaveRegisterCompiler.InputHeaderWords + lane * VectorRegisters;
            var right = (uint)(100 + lane);

            input[start] = equality && lane % 4 == 0
                ? right
                : lane % 2 == 0
                    ? right - 1
                    : right + 1;

            input[start + 1] = right;

            input
                .AsSpan(
                    start: start + 2,
                    length: 3)
                .Fill(value: Canary);
        }

        return input;
    }

    public static uint[] Expected(
        bool wave64,
        ReadOnlySpan<uint> input)
    {
        var lanes = wave64
            ? 64
            : 32;

        if (input.Length != WaveRegisterCompiler.InputHeaderWords + lanes * VectorRegisters)
        {
            throw new ArgumentException(message: "Unexpected wave probe input extent.");
        }

        var result = new uint[WaveRegisterCompiler.OutputHeaderWords + lanes * VectorRegisters];

        input[..102]
            .CopyTo(destination: result);

        input[WaveRegisterCompiler.InputHeaderWords..]
            .CopyTo(destination: result.AsSpan(start: WaveRegisterCompiler.OutputHeaderWords));

        result
            .AsSpan(
                start: 0,
                length: 5)
            .Clear();

        for (var lane = 0; lane < lanes; lane++)
        {
            var bit = 1U << (lane & 31);
            var half = lane >> 5;
            var active = (input[index: 103 + half] & bit) != 0;
            var start = WaveRegisterCompiler.OutputHeaderWords + lane * VectorRegisters;

            if (!active)
            {
                continue;
            }

            var left = result[start];
            var right = result[start + 1];
            var equal = left == right;
            var less = left < right;

            if (equal)
            {
                result[half] |= bit;
            }

            if (less)
            {
                result[2 + half] |= bit;
            }

            result[start + 2] = equal
                ? right
                : 7;

            result[start + 3] = less
                ? right
                : left;

            if (!equal)
            {
                result[start + 4] = 9;
            }
        }

        result[4] = (result[0] | result[1]) != 0
            ? 1U
            : 0U;

        result[102] = result[4]; // SCC from the AND of VCC with EXEC.
        result[103] = 1; // Executed endpgm.

        return result;
    }

    internal static void Verify()
    {
        foreach (var wave64 in new[] { false, true })
        {
            var source = WaveRegisterCompiler.Lower(
                code: Code(wave64: wave64),
                wave64: wave64,
                vgprs: VectorRegisters);

            if (!source.Contains(
                    value: "vccMask",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "selectMask",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "pc=((vccMask.x|vccMask.y)==0u)",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "execMask=MaskBallot",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "uint2 ballot=uint2(ballotLow,ballotHigh)",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "inputVectorIndex",
                    comparisonType: StringComparison.Ordinal)
                || !source.Contains(
                    value: "outputVectorIndex",
                    comparisonType: StringComparison.Ordinal)
                || source.Contains(
                    value: "switch(pc)",
                    comparisonType: StringComparison.Ordinal)
                || source.Contains(
                    value: "ballot[laneIndex",
                    comparisonType: StringComparison.Ordinal)
                || source.Contains(
                    value: "ballotHighLane",
                    comparisonType: StringComparison.Ordinal)
                != wave64)
            {
                throw new InvalidOperationException(message: "Wave mask HLSL lowering contract failed.");
            }

            var matching = Expected(
                wave64: wave64,
                input: Input(
                    wave64: wave64,
                    equality: true));

            var empty = Expected(
                wave64: wave64,
                input: Input(
                    wave64: wave64,
                    equality: false));

            if (matching[0] == 0
                || (wave64 && matching[1] == 0)
                || (!wave64 && matching[1] != 0)
                || matching[4] != 1
                || empty[4] != 0
                || empty[0] != 0
                || empty[1] != 0
                || matching[103] != 1
                || empty[103] != 1)
            {
                throw new InvalidOperationException(message: "Authored wave mask reference contract failed.");
            }
        }

        // Wave32 must refuse high mask writes and VOP3 modifier encodings.
        ExpectRefused(
            words: [0xbeeb0381, End],
            wave64: false);

        ExpectRefused(
            words: [0xd4c20102, 0x00020300, End],
            wave64: true);

        ExpectRefused(
            words: [0xd5010003, 0x000e0300, End],
            wave64: true); // odd SGPR pair

        Console.WriteLine(value: "Logical VCC/EXEC and conditional-select source contracts passed (CPU only).");
    }

    private static void ExpectRefused(
        ReadOnlySpan<uint> words,
        bool wave64)
    {
        var bytes = new byte[words.Length * sizeof(uint)];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: bytes.AsSpan(start: index * sizeof(uint)),
                value: words[index: index]);
        }

        try
        {
            _ = WaveRegisterCompiler.Lower(
                code: bytes,
                wave64: wave64,
                vgprs: VectorRegisters);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Unsupported logical mask encoding accepted.");
    }
}
