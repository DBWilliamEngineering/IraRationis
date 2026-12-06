// /*
//  * @file WorkgroupProgramCounterContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupProgramCounterContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WorkgroupProgramCounterContracts.cs
 * @description Verifies the workgroup reference's statically resolved PC-relative branches.
 * @author Damon William
 * @date 2026-12-05
 */

using System.Runtime.InteropServices;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupProgramCounterContracts
{
    private const uint LoadOutputDescriptor = 0xF4080004;

    private const uint NullScalarOffset = 0xFA000000;

    private const uint ReadPcPair = 0xBE8C1F00;

    private const uint AddLiteralToPcLow = 0x800CFF0C;

    private const uint SubtractLiteralFromPcLow = 0x808CFF0C;

    private const uint AddCarryToPcHigh = 0x820D800D;

    private const uint AddNegativeCarryToPcHigh = 0x820DC10D;

    private const uint SubtractBorrowFromPcHigh = 0x828D800D;

    private const uint JumpFromPcPair = 0xBE80200C;

    private const uint MovePcLowToOutput = 0x7E02020C;

    private const uint MovePcHighToOutput = 0x7E02020D;

    private const uint MoveSccToOutput = 0x7E0202FD;

    private const uint StoreOutput = 0xE0700000;

    private const uint StoreOutputOperands = 0x80000100;

    private const uint EndProgram = 0xBF810000;

    private const int DescriptorUserDataRegister = 8;

    private const int ExecLowRegister = 126;

    private const int OutputWords = 3;

    private const int VectorRegisters = 2;

    internal static void Verify()
    {
        VerifyForwardAddition();
        VerifyBackwardBranches();
        VerifyRefusals();
        VerifyShaderReferenceLowering();
    }

    private static void VerifyShaderReferenceLowering()
    {
        // Authored, resource-free trampoline. The target is the second END, at byte 24.
        uint[] words =
        [
            ReadPcPair, AddLiteralToPcLow, 20, AddCarryToPcHigh,
            JumpFromPcPair, EndProgram, EndProgram
        ];

        var code = MemoryMarshal.AsBytes(span: words.AsSpan());
        var scalar = ScalarFlowCompiler.Lower(code: code);

        var wave = WaveRegisterCompiler.Lower(
            code: code,
            wave64: true,
            vgprs: VectorRegisters);

        const string read = "scalarRegisters[12]=4u; scalarRegisters[13]=0u;";
        const string branch = "scalarRegisters[12]==24u && scalarRegisters[13]==0u";

        if (!scalar.Contains(
                value: read,
                comparisonType: StringComparison.Ordinal)
            || !scalar.Contains(
                value: branch,
                comparisonType: StringComparison.Ordinal)
            || !wave.Contains(
                value: read,
                comparisonType: StringComparison.Ordinal)
            || !wave.Contains(
                value: branch,
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                message: "Proven PC-relative branch did not lower in both shader reference backends.");
        }

        uint[] invalid = [ReadPcPair, EndProgram];

        VerifyShaderReferenceRefusal(
            words: invalid,
            wave: false);

        VerifyShaderReferenceRefusal(
            words: invalid,
            wave: true);

        // S_BFE_U32 and S_BFE_I32 use different extension rules but the same bounds.
        uint[] extract = [0x938C8000U, 0x940C8000U, EndProgram];
        var extracted = ScalarFlowCompiler.Lower(code: MemoryMarshal.AsBytes(span: extract.AsSpan()));

        if (!extracted.Contains(
                value: "uint bitWidth=min",
                comparisonType: StringComparison.Ordinal)
            || !extracted.Contains(
                value: "result|=~bitMask",
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "Bounded scalar bit-field extraction was not emitted.");
        }
    }

    private static void VerifyShaderReferenceRefusal(
        uint[] words,
        bool wave)
    {
        try
        {
            var code = MemoryMarshal.AsBytes(span: words.AsSpan());

            _ = wave
                ? WaveRegisterCompiler.Lower(
                    code: code,
                    wave64: true,
                    vgprs: VectorRegisters)
                : ScalarFlowCompiler.Lower(code: code);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(
            message: "Unproven code address was admitted by a shader reference backend.");
    }

    private static void VerifyForwardAddition()
    {
        const uint expectedPc = 32;
        const uint readInstructionEnd = 12;

        VerifyBranch(
            code:
            [
                LoadOutputDescriptor, NullScalarOffset,
                ReadPcPair, AddLiteralToPcLow, expectedPc - readInstructionEnd,
                AddCarryToPcHigh, JumpFromPcPair, EndProgram,
                MovePcLowToOutput, StoreOutput, StoreOutputOperands,
                MovePcHighToOutput, StoreOutput + sizeof(uint), StoreOutputOperands,
                MoveSccToOutput, StoreOutput + 2 * sizeof(uint), StoreOutputOperands, EndProgram
            ],
            expectedPc: expectedPc,
            expectedScc: 0);
    }

    private static void VerifyBackwardBranches()
    {
        const uint expectedPc = 12;
        const uint readInstructionEnd = 56;
        const uint enterTrampoline = 0xBF82000A;
        const int arithmeticLow = 14;
        const int displacement = 15;
        const int arithmeticHigh = 16;

        uint[] code =
        [
            LoadOutputDescriptor, NullScalarOffset, enterTrampoline,
            MovePcLowToOutput, StoreOutput, StoreOutputOperands,
            MovePcHighToOutput, StoreOutput + sizeof(uint), StoreOutputOperands,
            MoveSccToOutput, StoreOutput + 2 * sizeof(uint), StoreOutputOperands, EndProgram,
            ReadPcPair, AddLiteralToPcLow, unchecked(expectedPc - readInstructionEnd),
            AddNegativeCarryToPcHigh, JumpFromPcPair
        ];

        VerifyBranch(
            code: code,
            expectedPc: expectedPc,
            expectedScc: 1);

        code[arithmeticLow] = SubtractLiteralFromPcLow;
        code[displacement] = readInstructionEnd - expectedPc;
        code[arithmeticHigh] = SubtractBorrowFromPcHigh;

        VerifyBranch(
            code: code,
            expectedPc: expectedPc,
            expectedScc: 0);

        code[arithmeticHigh] = AddCarryToPcHigh;

        Reject(
            code: code,
            failure: "Mixed add/borrow operations may not establish an indirect target.");
    }

    private static void VerifyRefusals()
    {
        const uint skipLowArithmetic = 0xBF840003;
        const uint branchDisplacement = 16;

        Reject(
            code: [ReadPcPair, EndProgram],
            failure: "Standalone GETPC would expose an unproven code address.");

        Reject(
            code: [JumpFromPcPair, EndProgram],
            failure: "A computed jump without proven target must remain unsupported.");

        Reject(
            code:
            [
                skipLowArithmetic, ReadPcPair, AddLiteralToPcLow, branchDisplacement,
                AddCarryToPcHigh, JumpFromPcPair, EndProgram
            ],
            failure: "An alternate edge bypassing the low arithmetic must be rejected.");
    }

    private static void VerifyBranch(
        uint[] code,
        uint expectedPc,
        uint expectedScc)
    {
        var program = Compile(code: code);

        var arena = NativeBufferArena.Create(
            views:
            [
                new NativeBufferRegion(
                    BackingIdentity: 1,
                    OffsetBytes: 0,
                    LengthBytes: OutputWords * sizeof(uint),
                    NativeStride: 1,
                    Writable: true)
            ]);

        var registers = new uint[program.RegisterWords];
        registers[DescriptorUserDataRegister] = NativeBufferWorkgroupProgram.DescriptorTableAddress;
        registers[ExecLowRegister] = 1;
        var output = new uint[OutputWords];
        var written = new ulong[arena.WriteMaskCount];

        program.Execute(
            arena: arena,
            words: output,
            written: written,
            initialRegisters: registers);

        if (!output
                .AsSpan()
                .SequenceEqual(other: [expectedPc, 0U, expectedScc])
            || written[0] != 0b111)
        {
            throw new InvalidOperationException(
                message: "PC-relative branch did not preserve its register pair and final SCC.");
        }
    }

    private static NativeBufferWorkgroupProgram Compile(
        uint[] code)
    {
        return NativeBufferWorkgroupProgram.Compile(
            code: MemoryMarshal.AsBytes(span: code.AsSpan()),
            vectorRegisters: VectorRegisters,
            localBytes: 0,
            waveCount: 1);
    }

    private static void Reject(
        uint[] code,
        string failure)
    {
        try
        {
            _ = Compile(code: code);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException(message: failure);
    }
}
