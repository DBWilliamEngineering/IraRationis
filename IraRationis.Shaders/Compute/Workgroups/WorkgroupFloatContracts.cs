/*
 * @file WorkgroupFloatContracts.cs
 * @description Verifies authored FP32 instructions through bounded workgroup staging and memory publication.
 * @author Damon William
 * @date 2026-12-05
 */

using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupFloatContracts
{
    private const int VectorRegisters = 4;
    private const int InstructionOpcodeShift = 25;
    private const uint FloatOperandRegisters = (3U << 17) | (2U << 9) | 0x101U;
    private const int UnaryOpcodeShift = 9;
    private const uint UnaryFloatRegisters = 0x7E000000U | (3U << 17) | 0x101U;
    private const int EntryActiveMask = 126;
    private const int DescriptorTableRegister = 8;
    private const uint LoadFirstView = 0xF4080004;
    private const uint NullOffset = 0xFA000000;
    private const uint WaitForMemory = 0xBF8C0000;
    private const uint StoreFirstOperand = 0x80000100;
    private const uint StoreResult = 0x80000300;
    private const uint StoreDwordWithOffset = 0xE0701000;
    private const uint EndProgram = 0xBF810000;
    private const uint NegativeZero = 0x80000000;
    private const uint QuietNaN = 0x7FC00000;
    private const uint SmallestSubnormal = 1;
    private const uint SmallestNormal = 0x00800000;
    private const uint Sentinel = 0xDEADBEEF;
    private const ulong PriorDirty = 0x55;

    internal static void Verify()
    {
        VerifyExplicitAdmission();
        VerifyCase(WorkgroupFloatAlu.Add, Bits(1.25f), Bits(0.5f), QuietNaN, Bits(1.75f));
        VerifyCase(WorkgroupFloatAlu.Subtract, Bits(1.25f), Bits(0.5f), QuietNaN, Bits(0.75f));
        VerifyCase(WorkgroupFloatAlu.SubtractReverse, Bits(1.25f), Bits(0.5f), QuietNaN, Bits(-0.75f));
        VerifyCase(WorkgroupFloatAlu.MultiplyLegacy, NegativeZero, Bits(2.0f), QuietNaN, 0);
        VerifyCase(WorkgroupFloatAlu.Multiply, NegativeZero, Bits(2.0f), QuietNaN, NegativeZero);
        VerifyCase(WorkgroupFloatAlu.Minimum, 0, NegativeZero, QuietNaN, NegativeZero);
        VerifyCase(WorkgroupFloatAlu.Maximum, NegativeZero, 0, QuietNaN, 0);
        VerifyCase(WorkgroupFloatAlu.Minimum, Bits(-2.0f), Bits(1.0f), QuietNaN, Bits(-2.0f));
        VerifyCase(WorkgroupFloatAlu.Maximum, Bits(-2.0f), Bits(1.0f), QuietNaN, Bits(1.0f));

        // (1 + 2^-23) * (1 - 2^-23) - 1 produces -2^-46 only with a fused operation.
        VerifyCase(WorkgroupFloatAlu.FusedAccumulate, 0x3F800001, 0x3F7FFFFE, Bits(-1.0f), 0xA8800000);
        VerifyCase(WorkgroupFloatAlu.Add, QuietNaN, Bits(1.0f), 0, null);
        VerifyCase(WorkgroupFloatAlu.Add, SmallestSubnormal, Bits(1.0f), 0, null);
        VerifyCase(WorkgroupFloatAlu.Multiply, SmallestNormal, Bits(0.5f), 0, null);
        VerifyCase(WorkgroupFloatAlu.FusedAccumulate, Bits(1.0f), Bits(2.0f), QuietNaN, null);

        // Assert rounded mathematical values. The device instructions permit 1 ULP error.
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, Bits(3.0f), 0x3EAAAAAB);
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, Bits(-2.0f), Bits(-0.5f));
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, Bits(2.0f), 0x3FB504F3);
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, NegativeZero, NegativeZero);
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, 0, 0);
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, Bits(-1.0f), null);
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, SmallestSubnormal, null);
        VerifyApproximation(WorkgroupFloatAlu.SquareRoot, QuietNaN, null);
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, Bits(float.PositiveInfinity), null);
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, NegativeZero, null);
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, Bits(float.MaxValue), null);
        VerifyApproximation(WorkgroupFloatAlu.Reciprocal, 0x7E800000, null);

        Console.WriteLine("DGTE bounded FP32 wave reference passed bit, EXEC and transactional output checks.");
    }

    private static void VerifyExplicitAdmission()
    {
        VerifyRefusal(EncodeOperation(WorkgroupFloatAlu.Minimum), false, false);
        VerifyRefusal(EncodeUnaryOperation(WorkgroupFloatAlu.SquareRoot), true, false);
        VerifyRefusal(EncodeUnaryOperation(WorkgroupFloatAlu.SquareRoot), false, true);
    }

    private static void VerifyRefusal(uint instruction, bool finite, bool approximate)
    {
        uint[] words = [instruction, EndProgram];

        try
        {
            _ = NativeBufferWorkgroupProgram.Compile(MemoryMarshal.AsBytes(words.AsSpan()), VectorRegisters, 0, 1,
                allowFiniteFloat32: finite, allowApproximateFloat32: approximate);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException("FP32 wave arithmetic was admitted without the reference opt-in.");
    }

    private static void VerifyApproximation(int opcode, uint operand, uint? expected)
    {
        VerifyCase(opcode, operand, QuietNaN, QuietNaN, expected, approximate: true);
    }

    private static void VerifyCase(int opcode, uint left, uint right, uint accumulator, uint? expected,
        bool approximate = false)
    {
        var instruction = approximate ? EncodeUnaryOperation(opcode) : EncodeOperation(opcode);
        uint[] words =
        [
            LoadFirstView, NullOffset, WaitForMemory, StoreDwordWithOffset, StoreFirstOperand,
            instruction, StoreDwordWithOffset, StoreResult, WaitForMemory, EndProgram
        ];
        var arena = NativeBufferArena.Create([new(1, 0, 2 * sizeof(uint), 1, true)]);
        var program = NativeBufferWorkgroupProgram.Compile(MemoryMarshal.AsBytes(words.AsSpan()), VectorRegisters,
            0, 1, allowFiniteFloat32: true, allowApproximateFloat32: approximate);
        var registers = new uint[program.RegisterWords];
        registers[DescriptorTableRegister] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
        registers[EntryActiveMask] = 1;
        var vectorStart = NativeBufferWorkgroupProgram.ScalarWordsPerWave;
        var lanes = NativeBufferWorkgroupProgram.LanesPerWave;

        registers.AsSpan(vectorStart, lanes).Fill(sizeof(uint));
        registers.AsSpan(vectorStart + lanes, 3 * lanes).Fill(QuietNaN);
        registers[vectorStart] = 0;
        registers[vectorStart + lanes] = left;
        registers[vectorStart + 2 * lanes] = right;
        registers[vectorStart + 3 * lanes] = accumulator;

        uint[] output = [Sentinel, Sentinel];
        ulong[] dirty = [PriorDirty];

        try
        {
            program.Execute(arena, output, dirty, registers);
        }
        catch (InvalidDataException exception) when (expected is null &&
                                                      exception.Message.Contains("FP32 reference", StringComparison.Ordinal))
        {
            if (output[0] != Sentinel || output[1] != Sentinel || dirty[0] != PriorDirty)
            {
                throw new InvalidOperationException("An unsupported FP32 domain published partial workgroup writes.");
            }

            return;
        }

        if (expected is null || output[0] != expected.Value || output[1] != Sentinel || dirty[0] != 1)
        {
            throw new InvalidOperationException($"FP32 opcode 0x{opcode:X} produced unexpected bits or active writes.");
        }
    }

    private static uint EncodeOperation(int opcode)
    {
        return ((uint)opcode << InstructionOpcodeShift) | FloatOperandRegisters;
    }

    private static uint EncodeUnaryOperation(int opcode)
    {
        return UnaryFloatRegisters | ((uint)opcode << UnaryOpcodeShift);
    }

    private static uint Bits(float value)
    {
        return BitConverter.SingleToUInt32Bits(value);
    }
}
