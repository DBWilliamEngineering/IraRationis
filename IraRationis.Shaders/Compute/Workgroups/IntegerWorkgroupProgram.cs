/*
 * @file IntegerWorkgroupProgram.cs
 * @description Compiles the supported GFX10 integer workgroup operations and runs their barrier phases.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers;
using System.Buffers.Binary;
using IraRationis.Shaders.Native;
using static IraRationis.Shaders.Compute.Workgroups.IntegerWorkgroupOperation;

namespace IraRationis.Shaders.Compute.Workgroups;

internal sealed class IntegerWorkgroupProgram(
    IntegerWorkgroupInstruction[] instructions,
    int vectorRegisters,
    int localWords)
{
    private const int MaximumCodeBytes = 16 * 1024;
    private const int MaximumLocalBytes = 32 * 1024;
    private const int MaximumVectorRegisters = 256;
    private const int MaximumBarriers = 64;
    private const int BitsPerMask = sizeof(ulong) * 8;

    public static IntegerWorkgroupProgram Compile(ReadOnlySpan<byte> code, int vectorRegisters, int localBytes)
    {
        if (code.Length is 0 or > MaximumCodeBytes || vectorRegisters is <= 0 or > MaximumVectorRegisters ||
            localBytes is <= 0 or > MaximumLocalBytes || localBytes % sizeof(uint) != 0)
        {
            throw new NotSupportedException("GFX10 integer workgroup dimensions are outside the execution limits.");
        }

        var decoded = Gfx10ControlFlow.Decode(code);
        Span<int> offsets = stackalloc int[code.Length / sizeof(uint)];
        offsets.Fill(-1);

        for (var index = 0; index < decoded.Length; index++)
        {
            offsets[decoded[index].Offset / sizeof(uint)] = index;
        }

        var operations = new IntegerWorkgroupInstruction[decoded.Length];

        for (var index = 0; index < decoded.Length; index++)
        {
            var instruction = decoded[index];
            var operation = DecodeOperation(instruction);

            if (operation == None || !SupportsEncoding(instruction))
            {
                throw new NotSupportedException(
                    $"GFX10 integer workgroup rejects {instruction.Encoding}/{instruction.Opcode:X} at 0x{instruction.Offset:X}.");
            }

            var literal = BinaryPrimitives.ReadUInt32LittleEndian(code[(instruction.Next - sizeof(uint))..]);
            var target = instruction.Flow is Gfx10Flow.Jump or Gfx10Flow.Conditional
                ? offsets[instruction.Target / sizeof(uint)]
                : -1;

            operations[index] = new IntegerWorkgroupInstruction(operation, instruction, literal, target);
        }

        return new IntegerWorkgroupProgram(operations, vectorRegisters, localBytes / sizeof(uint));
    }

    public void Execute(Span<uint> words, Span<ulong> written, ReadOnlySpan<IntegerWorkgroupBuffer> buffers)
    {
        var waveWords = IntegerWorkgroupWave.RequiredWords(vectorRegisters);
        var scratch = ArrayPool<uint>.Shared.Rent(2 * waveWords + localWords);

        try
        {
            Span<ulong> localInitialized = stackalloc ulong[(localWords + BitsPerMask - 1) / BitsPerMask];
            localInitialized.Clear();
            written.Clear();

            var firstWave = new IntegerWorkgroupWave(scratch.AsSpan(0, waveWords), 0);
            var secondWave = new IntegerWorkgroupWave(scratch.AsSpan(waveWords, waveWords), IntegerWorkgroupWave.Lanes);
            var memory = new IntegerWorkgroupMemory(words, written, buffers, scratch.AsSpan(2 * waveWords, localWords),
                localInitialized);

            for (var phase = 0; phase <= MaximumBarriers; phase++)
            {
                // Each wave runs to the next group barrier. Ascending lane order serializes LDS atomics.
                var firstBarrier = firstWave.Run(instructions, memory);
                var secondBarrier = secondWave.Run(instructions, memory);

                if (firstBarrier != secondBarrier)
                {
                    throw new InvalidDataException(
                        $"GFX10 workgroup diverged at barriers 0x{firstBarrier:X} and 0x{secondBarrier:X}.");
                }

                if (firstBarrier == IntegerWorkgroupWave.Terminated)
                {
                    return;
                }
            }

            throw new InvalidDataException("GFX10 integer workgroup exceeded its barrier budget.");
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(scratch);
        }
    }

    private static bool SupportsEncoding(Gfx10Instruction instruction)
    {
        // Check the operand modifiers that the integer backend can represent.
        return instruction.Encoding switch
        {
            Gfx10Encoding.Vop3 when instruction.Opcode != 0x180 =>
                (instruction.Word0 & 0x0000FF00) == 0 && (instruction.Word1 & 0xF8000000) == 0,
            Gfx10Encoding.Smem => instruction.Word1 >> 25 == IntegerWorkgroupWave.NullScalarRegister,
            Gfx10Encoding.Ds => (instruction.Word0 & 0x00010000) == 0,
            Gfx10Encoding.Mubuf => (instruction.Word1 & 0x00E00000) == 0,
            _ => true
        };
    }

    private static IntegerWorkgroupOperation DecodeOperation(Gfx10Instruction instruction)
    {
        return (instruction.Encoding, instruction.Opcode) switch
        {
            (Gfx10Encoding.Sopp, 0x20) or
                (Gfx10Encoding.Sopp, 0x00) or
                (Gfx10Encoding.Sopp, 0x0C) or
                (Gfx10Encoding.Sopk, 0x17) or
                (Gfx10Encoding.Vop3, 0x180) => Ordering,
            (Gfx10Encoding.Sopp, 0x01) => End,
            (Gfx10Encoding.Sopp, 0x02) => Branch,
            (Gfx10Encoding.Sopp, 0x04) => BranchScalarFalse,
            (Gfx10Encoding.Sopp, 0x05) => BranchScalarTrue,
            (Gfx10Encoding.Sopp, 0x06) => BranchVectorZero,
            (Gfx10Encoding.Sopp, 0x07) => BranchVectorNonzero,
            (Gfx10Encoding.Sopp, 0x08) => BranchExecZero,
            (Gfx10Encoding.Sopp, 0x0A) => GroupBarrier,
            (Gfx10Encoding.Sop1, 0x10) => PopulationCount,
            (Gfx10Encoding.Sop1, 0x24) => SaveAndExec,
            (Gfx10Encoding.Sop1, 0x03) => MoveScalar,
            (Gfx10Encoding.Sop1, 0x04) => MoveScalarPair,
            (Gfx10Encoding.Sop2, 0x11) => OrScalarPair,
            (Gfx10Encoding.Sop2, 0x13) => XorScalarPair,
            (Gfx10Encoding.Sop2, 0x15) => AndNotScalarPair,
            (Gfx10Encoding.Sop2, 0x02) => AddSignedScalar,
            (Gfx10Encoding.Sop2, 0x0E) => AndScalar,
            (Gfx10Encoding.Sop2, 0x0F) => AndScalarPair,
            (Gfx10Encoding.Sop2, 0x1E) => ShiftScalarLeft,
            (Gfx10Encoding.Sopc, 0x06) => CompareScalarEqual,
            (Gfx10Encoding.Smem, 0x02) => LoadTableDescriptor,
            (Gfx10Encoding.Smem, 0x08) => LoadConstant,
            (Gfx10Encoding.Smem, 0x0A) => LoadConstantQuad,
            (Gfx10Encoding.Vop1, 0x37) => NotVector,
            (Gfx10Encoding.Vop1, 0x01) => MoveVector,
            (Gfx10Encoding.Vop1, 0x02) => ReadFirstLane,
            (Gfx10Encoding.Vop2, 0x13) => MinimumVector,
            (Gfx10Encoding.Vop2, 0x18) => ShiftVectorArithmeticRight,
            (Gfx10Encoding.Vop2, 0x25) => AddVector,
            (Gfx10Encoding.Vop2, 0x26) => SubtractVector,
            (Gfx10Encoding.Vop2, 0x27) => SubtractVectorReverse,
            (Gfx10Encoding.Vop2, 0x01) or (Gfx10Encoding.Vop3, 0x101) => SelectVector,
            (Gfx10Encoding.Vop2, 0x1A) or (Gfx10Encoding.Vop3, 0x11A) => ShiftVectorLeft,
            (Gfx10Encoding.Vop2, 0x1B) => AndVector,
            (Gfx10Encoding.Vop3, 0x81) or (Gfx10Encoding.Vopc, 0x81) => CompareSignedLess,
            (Gfx10Encoding.Vop3, 0x84) => CompareSignedGreater,
            (Gfx10Encoding.Vop3, 0x360) => ReadLane,
            (Gfx10Encoding.Vop3, 0x365) => CountLowerLanes,
            (Gfx10Encoding.Vop3, 0x366) => CountUpperLanes,
            (Gfx10Encoding.Vop3, 0x372) => OrThreeVectors,
            (Gfx10Encoding.Vop3, 0x36D) => AddThreeVectors,
            (Gfx10Encoding.Vop3, 0xC1) or (Gfx10Encoding.Vopc, 0xD1) => CompareUnsignedLess,
            (Gfx10Encoding.Vop3, 0xC2) or
                (Gfx10Encoding.Vopc, 0xC2) or
                (Gfx10Encoding.Vopc, 0xD2) => CompareEqual,
            (Gfx10Encoding.Vop3, 0xC5) or
                (Gfx10Encoding.Vopc, 0xC5) or
                (Gfx10Encoding.Vopc, 0xD5) => CompareNotEqual,
            (Gfx10Encoding.Vop3, 0xC6) or
                (Gfx10Encoding.Vopc, 0xC6) or
                (Gfx10Encoding.Vopc, 0xD6) => CompareUnsignedGreaterOrEqual,
            (Gfx10Encoding.Vopc, 0xC4) or (Gfx10Encoding.Vopc, 0xD4) => CompareUnsignedGreater,
            (Gfx10Encoding.Ds, 0x20) => AddLocalReturn,
            (Gfx10Encoding.Ds, 0x30) => CompareStoreLocalReturn,
            (Gfx10Encoding.Ds, 0x36) => ReadLocal,
            (Gfx10Encoding.Ds, 0x37) => ReadLocalPair,
            (Gfx10Encoding.Ds, 0x38) => ReadLocalStridedPair,
            (Gfx10Encoding.Ds, 0x0D) => WriteLocal,
            (Gfx10Encoding.Ds, 0x0E) => WriteLocalPair,
            (Gfx10Encoding.Ds, 0x0F) => WriteLocalStridedPair,
            (Gfx10Encoding.Mubuf, 0x0C) => LoadBuffer,
            (Gfx10Encoding.Mubuf, 0x1C) => StoreBuffer,
            (Gfx10Encoding.Mubuf, 0x1D) => StoreBufferPair,
            (Gfx10Encoding.Mubuf, 0x1F) => StoreBufferTriple,
            _ => None
        };
    }
}
