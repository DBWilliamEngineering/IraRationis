// /*
//  * @file WorkgroupFloatContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupFloatContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

        VerifyCase(
            opcode: WorkgroupFloatAlu.Add,
            left: Bits(value: 1.25f),
            right: Bits(value: 0.5f),
            accumulator: QuietNaN,
            expected: Bits(value: 1.75f));

        VerifyCase(
            opcode: WorkgroupFloatAlu.Subtract,
            left: Bits(value: 1.25f),
            right: Bits(value: 0.5f),
            accumulator: QuietNaN,
            expected: Bits(value: 0.75f));

        VerifyCase(
            opcode: WorkgroupFloatAlu.SubtractReverse,
            left: Bits(value: 1.25f),
            right: Bits(value: 0.5f),
            accumulator: QuietNaN,
            expected: Bits(value: -0.75f));

        VerifyCase(
            opcode: WorkgroupFloatAlu.MultiplyLegacy,
            left: NegativeZero,
            right: Bits(value: 2.0f),
            accumulator: QuietNaN,
            expected: 0);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Multiply,
            left: NegativeZero,
            right: Bits(value: 2.0f),
            accumulator: QuietNaN,
            expected: NegativeZero);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Minimum,
            left: 0,
            right: NegativeZero,
            accumulator: QuietNaN,
            expected: NegativeZero);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Maximum,
            left: NegativeZero,
            right: 0,
            accumulator: QuietNaN,
            expected: 0);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Minimum,
            left: Bits(value: -2.0f),
            right: Bits(value: 1.0f),
            accumulator: QuietNaN,
            expected: Bits(value: -2.0f));

        VerifyCase(
            opcode: WorkgroupFloatAlu.Maximum,
            left: Bits(value: -2.0f),
            right: Bits(value: 1.0f),
            accumulator: QuietNaN,
            expected: Bits(value: 1.0f));

        // (1 + 2^-23) * (1 - 2^-23) - 1 produces -2^-46 only with a fused operation.
        VerifyCase(
            opcode: WorkgroupFloatAlu.FusedAccumulate,
            left: 0x3F800001,
            right: 0x3F7FFFFE,
            accumulator: Bits(value: -1.0f),
            expected: 0xA8800000);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Add,
            left: QuietNaN,
            right: Bits(value: 1.0f),
            accumulator: 0,
            expected: null);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Add,
            left: SmallestSubnormal,
            right: Bits(value: 1.0f),
            accumulator: 0,
            expected: null);

        VerifyCase(
            opcode: WorkgroupFloatAlu.Multiply,
            left: SmallestNormal,
            right: Bits(value: 0.5f),
            accumulator: 0,
            expected: null);

        VerifyCase(
            opcode: WorkgroupFloatAlu.FusedAccumulate,
            left: Bits(value: 1.0f),
            right: Bits(value: 2.0f),
            accumulator: QuietNaN,
            expected: null);

        // Assert rounded mathematical values. The device instructions permit 1 ULP error.
        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: Bits(value: 3.0f),
            expected: 0x3EAAAAAB);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: Bits(value: -2.0f),
            expected: Bits(value: -0.5f));

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: Bits(value: 2.0f),
            expected: 0x3FB504F3);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: NegativeZero,
            expected: NegativeZero);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: 0,
            expected: 0);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: Bits(value: -1.0f),
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: SmallestSubnormal,
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.SquareRoot,
            operand: QuietNaN,
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: Bits(value: float.PositiveInfinity),
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: NegativeZero,
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: Bits(value: float.MaxValue),
            expected: null);

        VerifyApproximation(
            opcode: WorkgroupFloatAlu.Reciprocal,
            operand: 0x7E800000,
            expected: null);

        Console.WriteLine(value: "DGTE bounded FP32 wave reference passed bit, EXEC and transactional output checks.");
    }

    private static void VerifyExplicitAdmission()
    {
        VerifyRefusal(
            instruction: EncodeOperation(opcode: WorkgroupFloatAlu.Minimum),
            finite: false,
            approximate: false);

        VerifyRefusal(
            instruction: EncodeUnaryOperation(opcode: WorkgroupFloatAlu.SquareRoot),
            finite: true,
            approximate: false);

        VerifyRefusal(
            instruction: EncodeUnaryOperation(opcode: WorkgroupFloatAlu.SquareRoot),
            finite: false,
            approximate: true);
    }

    private static void VerifyRefusal(
        uint instruction,
        bool finite,
        bool approximate)
    {
        uint[] words = [instruction, EndProgram];

        try
        {
            _ = NativeBufferWorkgroupProgram.Compile(
                code: MemoryMarshal.AsBytes(span: words.AsSpan()),
                vectorRegisters: VectorRegisters,
                localBytes: 0,
                waveCount: 1,
                allowFiniteFloat32: finite,
                allowApproximateFloat32: approximate);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(message: "FP32 wave arithmetic was admitted without the reference opt-in.");
    }

    private static void VerifyApproximation(
        int opcode,
        uint operand,
        uint? expected)
    {
        VerifyCase(
            opcode: opcode,
            left: operand,
            right: QuietNaN,
            accumulator: QuietNaN,
            expected: expected,
            approximate: true);
    }

    private static void VerifyCase(
        int opcode,
        uint left,
        uint right,
        uint accumulator,
        uint? expected,
        bool approximate = false)
    {
        var instruction = approximate
            ? EncodeUnaryOperation(opcode: opcode)
            : EncodeOperation(opcode: opcode);

        uint[] words =
        [
            LoadFirstView, NullOffset, WaitForMemory, StoreDwordWithOffset, StoreFirstOperand,
            instruction, StoreDwordWithOffset, StoreResult, WaitForMemory, EndProgram
        ];

        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: 2 * sizeof(uint),
                    NativeStride: 1,
                    Writable: true)
            ]);

        var program = NativeBufferWorkgroupProgram.Compile(
            code: MemoryMarshal.AsBytes(span: words.AsSpan()),
            vectorRegisters: VectorRegisters,
            localBytes: 0,
            waveCount: 1,
            allowFiniteFloat32: true,
            allowApproximateFloat32: approximate);

        var registers = new uint[program.RegisterWords];
        registers[DescriptorTableRegister] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
        registers[EntryActiveMask] = 1;
        var vectorStart = NativeBufferWorkgroupProgram.ScalarWordsPerWave;
        var lanes = NativeBufferWorkgroupProgram.LanesPerWave;

        registers
            .AsSpan(
                start: vectorStart,
                length: lanes)
            .Fill(value: sizeof(uint));

        registers
            .AsSpan(
                start: vectorStart + lanes,
                length: 3 * lanes)
            .Fill(value: QuietNaN);

        registers[vectorStart] = 0;
        registers[vectorStart + lanes] = left;
        registers[vectorStart + 2 * lanes] = right;
        registers[vectorStart + 3 * lanes] = accumulator;

        uint[] output = [Sentinel, Sentinel];
        ulong[] dirty = [PriorDirty];

        try
        {
            program.Execute(
                arena: arena,
                words: output,
                written: dirty,
                initialRegisters: registers);
        }
        catch (InvalidDataException exception) when (expected is null
                                                     && exception.Message.Contains(
                                                         value: "FP32 reference",
                                                         comparisonType: StringComparison.Ordinal))
        {
            if (output[0] != Sentinel || output[1] != Sentinel || dirty[0] != PriorDirty)
            {
                throw new InvalidOperationException(
                    message: "An unsupported FP32 domain published partial workgroup writes.");
            }

            return;
        }

        if (expected is null || output[0] != expected.Value || output[1] != Sentinel || dirty[0] != 1)
        {
            throw new InvalidOperationException(
                message: $"FP32 opcode 0x{opcode:X} produced unexpected bits or active writes.");
        }
    }

    private static uint EncodeOperation(
        int opcode)
    {
        return ((uint)opcode << InstructionOpcodeShift) | FloatOperandRegisters;
    }

    private static uint EncodeUnaryOperation(
        int opcode)
    {
        return UnaryFloatRegisters | ((uint)opcode << UnaryOpcodeShift);
    }

    private static uint Bits(
        float value)
    {
        return BitConverter.SingleToUInt32Bits(value: value);
    }
}
