// /*
//  * @file IntegerWorkgroupProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
    private const int MaximumCodeBytes = 1024 * 1024;

    private const int MaximumLocalBytes = 64 * 1024;

    private const int MaximumVectorRegisters = 256;

    private const int MaximumBarriers = 64;

    private const int BitsPerMask = sizeof(ulong) * 8;

    private const int ReadProgramCounterOpcode = 0x1F;

    private const int SetProgramCounterOpcode = 0x20;

    private const int WriteLaneOpcode = 0x361;

    private const int VectorOperandBits = 9;

    private const uint VectorOperandMask = (1U << VectorOperandBits) - 1;

    private const uint FirstInlineInteger = 128;

    private const uint LastInlineInteger = 208;

    private const uint MemoryRegister = 124;

    private const uint ExecLowRegister = 126;

    private const uint ExecHighRegister = 127;

    public static IntegerWorkgroupProgram Compile(
        ReadOnlySpan<byte> code,
        int vectorRegisters,
        int localBytes,
        bool allowFiniteFloat32 = false,
        bool allowApproximateFloat32 = false)
    {
        if (code.Length is 0 or > MaximumCodeBytes
            || vectorRegisters is <= 0 or > MaximumVectorRegisters
            || localBytes is < 0 or > MaximumLocalBytes
            || localBytes % sizeof(uint) != 0)
        {
            throw new NotSupportedException(
                message: "GFX10 integer workgroup dimensions are outside the execution limits.");
        }

        var graph = Gfx10BlockGraph.Decode(executable: code);
        var decoded = graph.Instructions;

        _ = Rdna2EntryPrelude.TrySkip(
            code: code,
            offset: out var preludeBytes);

        var operations = new IntegerWorkgroupInstruction[decoded.Length];

        for (var index = 0; index < decoded.Length; index++)
        {
            var instruction = decoded[index: index];
            var operation = DecodeOperation(instruction: instruction);

            // Generic typed VOP3A operations are admitted only after operand validation.
            // Do not extend the existing unverified legacy opcode alias to this backend.
            if (operation == None
                && instruction.Encoding == Gfx10Encoding.Vop3
                && instruction.Opcode != global::IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants.Vop3MultiplyLowOpcodeLegacyAlias
                && global::IraRationis.Shaders.Native.Semantics.VectorIntegerInstruction.TryDecode(instruction, vectorRegisters, out _))
            {
                operation = VectorExtended;
            }

            var vectorOperation = default(global::IraRationis.Shaders.Native.Semantics.IntegerVectorOperation);
            var vectorArity = global::IraRationis.Shaders.Native.Semantics.IntegerVectorOperationInfo.InvalidArity;
            if (operation == VectorExtended
                && !global::IraRationis.Shaders.Native.Semantics.VectorIntegerInstruction.TryGetOperation(
                    instruction.Encoding, instruction.Opcode, out vectorOperation, out vectorArity))
            {
                throw new InvalidDataException(message: "Unclassified extended vector operation.");
            }

            var floatModeRefused = operation == VectorFloat
                && (!allowFiniteFloat32 || (instruction.Encoding == Gfx10Encoding.Vop1 && !allowApproximateFloat32));

            var literal = BinaryPrimitives.ReadUInt32LittleEndian(source: code[(instruction.Next - sizeof(uint))..]);

            var imageFormRefused = operation == ReadImage
                && !WorkgroupImageDecoder.TryDecode(
                    instruction: instruction,
                    addressWord: WorkgroupImageDecoder.AddressExtension(
                        instruction: instruction,
                        finalWord: literal),
                    vectorRegisters: vectorRegisters,
                    access: out var _);

            if (operation == None
                || floatModeRefused
                || imageFormRefused
                || !SupportsEncoding(
                    instruction: instruction,
                    preludeBytes: preludeBytes)
                || (operation == ReadProgramCounter && !graph.IsProvenPcRead(instructionIndex: index)))
            {
                throw new NotSupportedException(
                    message:
                    $"GFX10 integer workgroup rejects {instruction.Encoding}/{instruction.Opcode:X} at 0x{instruction.Offset:X}.");
            }

            var target = graph.GetBranchTargetInstruction(instructionIndex: index);

            operations[index] = new IntegerWorkgroupInstruction(
                Operation: operation,
                Native: instruction,
                Literal: literal,
                Target: target)
            {
                VectorOperation = vectorOperation,
                VectorArity = checked((byte)vectorArity)
            };
        }

        return new IntegerWorkgroupProgram(
            instructions: operations,
            vectorRegisters: vectorRegisters,
            localWords: localBytes / sizeof(uint));
    }

    public void Execute(
        Span<uint> words,
        Span<ulong> written,
        ReadOnlySpan<IntegerWorkgroupBuffer> buffers)
    {
        ExecuteCore(
            words: words,
            written: written,
            buffers: buffers,
            waveCount: 2,
            initialRegisters: default(ReadOnlySpan<uint>));
    }

    // The reference ABI supplies complete register images rather than guessing guest user-data or IDs.
    internal void ExecuteReference(
        Span<uint> words,
        ReadOnlySpan<IntegerWorkgroupBuffer> buffers,
        int waveCount,
        ReadOnlySpan<uint> initialRegisters,
        ReadOnlySpan<NativeBufferDescriptor> descriptors,
        Dictionary<int, uint> pending,
        NativeWorkgroupImageTable? images)
    {
        if (waveCount is < 1 or > 16
            || initialRegisters.Length
            != waveCount * IntegerWorkgroupWave.RequiredWords(vectorRegisters: vectorRegisters))
        {
            throw new ArgumentException(message: "Reference workgroup register image does not match its wave count.");
        }

        ExecuteCore(
            words: words,
            written: [],
            buffers: buffers,
            waveCount: waveCount,
            initialRegisters: initialRegisters,
            descriptors: descriptors,
            pending: pending,
            images: images);
    }

    private void ExecuteCore(
        Span<uint> words,
        Span<ulong> written,
        ReadOnlySpan<IntegerWorkgroupBuffer> buffers,
        int waveCount,
        ReadOnlySpan<uint> initialRegisters,
        ReadOnlySpan<NativeBufferDescriptor> descriptors = default,
        Dictionary<int, uint>? pending = null,
        NativeWorkgroupImageTable? images = null)
    {
        var waveWords = IntegerWorkgroupWave.RequiredWords(vectorRegisters: vectorRegisters);
        var registerWords = checked(waveCount * waveWords);
        var scratch = ArrayPool<uint>.Shared.Rent(minimumLength: checked(registerWords + localWords));

        try
        {
            Span<ulong> localInitialized = stackalloc ulong[(localWords + BitsPerMask - 1) / BitsPerMask];
            Span<WorkgroupWaveProgress> progress = stackalloc WorkgroupWaveProgress[waveCount];
            localInitialized.Clear();
            progress.Clear();
            written.Clear();

            if (initialRegisters.IsEmpty)
            {
                for (var waveIndex = 0; waveIndex < waveCount; waveIndex++)
                {
                    _ = new IntegerWorkgroupWave(
                        registers: scratch.AsSpan(
                            start: waveIndex * waveWords,
                            length: waveWords),
                        laneOrigin: waveIndex * IntegerWorkgroupWave.Lanes);
                }
            }
            else
            {
                initialRegisters.CopyTo(
                    destination: scratch.AsSpan(
                        start: 0,
                        length: registerWords));
            }

            var memory = new IntegerWorkgroupMemory(
                words: words,
                written: written,
                buffers: buffers,
                local: scratch.AsSpan(
                    start: registerWords,
                    length: localWords),
                localInitialized: localInitialized,
                descriptors: descriptors,
                pending: pending,
                images: images);

            for (var phase = 0; phase <= MaximumBarriers; phase++)
            {
                var expectedBarrier = int.MinValue;

                // Deterministic reference schedule, not a GPU inter-wave ordering guarantee.
                for (var waveIndex = 0; waveIndex < waveCount; waveIndex++)
                {
                    var wave = new IntegerWorkgroupWave(
                        registers: scratch.AsSpan(
                            start: waveIndex * waveWords,
                            length: waveWords),
                        progress: progress[index: waveIndex]);

                    var barrier = wave.Run(
                        instructions: instructions,
                        memory: memory);

                    progress[index: waveIndex] = wave.Progress;

                    if (waveIndex == 0)
                    {
                        expectedBarrier = barrier;
                    }
                    else if (barrier != expectedBarrier)
                    {
                        throw new InvalidDataException(
                            message: $"GFX10 workgroup diverged at barriers 0x{expectedBarrier:X} and 0x{barrier:X}.");
                    }
                }

                if (expectedBarrier == IntegerWorkgroupWave.Terminated)
                {
                    return;
                }
            }

            throw new InvalidDataException(message: "GFX10 integer workgroup exceeded its barrier budget.");
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(array: scratch);
        }
    }

    private static bool SupportsEncoding(
        Gfx10Instruction instruction,
        int preludeBytes)
    {
        // Check operand modifiers before admitting the operation, not just its opcode.
        return instruction.Encoding switch
        {
            Gfx10Encoding.Vop3 when instruction.Opcode == 0x180 => instruction.Offset < preludeBytes,
            Gfx10Encoding.Vop3 when instruction.Opcode == WriteLaneOpcode =>
                SupportsLaneWrite(instruction: instruction),
            Gfx10Encoding.Vop3 =>
                (instruction.Word0 & 0x0000FF00) == 0 && (instruction.Word1 & 0xF8000000) == 0,
            Gfx10Encoding.Vop2 when (instruction.Word0 & 511U) is 0xe9 or 0xea or 0xfa =>
                instruction.Opcode == 0x25 && WorkgroupDpp.IsSupported(instruction: instruction),
            Gfx10Encoding.Vop1 or Gfx10Encoding.Vop2 or Gfx10Encoding.Vopc =>
                (instruction.Word0 & 511U) is not (0xe9 or 0xea or 0xf9 or 0xfa),
            Gfx10Encoding.Smem => WorkgroupMemoryForms.IsScalarLoad(instruction: instruction),
            Gfx10Encoding.Ds => (instruction.Word0 & 0x00010000) == 0,
            Gfx10Encoding.Mubuf => WorkgroupMemoryForms.IsVectorBuffer(instruction: instruction),
            var _ => true
        };
    }

    private static bool SupportsLaneWrite(
        in Gfx10Instruction instruction)
    {
        var data = instruction.Word1 & VectorOperandMask;
        var lane = (instruction.Word1 >> VectorOperandBits) & VectorOperandMask;

        return instruction.Bytes == 2 * sizeof(uint)
            && (instruction.Word0 & 0x0000FF00U) == 0
            && instruction.Word1 >> (2 * VectorOperandBits) == 0
            && (data < IntegerWorkgroupWave.OrdinaryScalarRegisters
                || data is MemoryRegister
                    or ExecLowRegister
                    or ExecHighRegister
                    or >= FirstInlineInteger and <= LastInlineInteger)
            && (lane < IntegerWorkgroupWave.OrdinaryScalarRegisters
                || lane is MemoryRegister or >= FirstInlineInteger and <= LastInlineInteger);
    }

    private static IntegerWorkgroupOperation DecodeOperation(
        Gfx10Instruction instruction)
    {
        return (instruction.Encoding, instruction.Opcode) switch
        {
            (Gfx10Encoding.Vop1, var opcode) when WorkgroupFloatAlu.SupportsApproximateOpcode(opcode: opcode) =>
                VectorFloat,
            (Gfx10Encoding.Vop2, var opcode) when WorkgroupFloatAlu.SupportsOpcode(opcode: opcode) => VectorFloat,
            (Gfx10Encoding.Vop2, 0x25) when (instruction.Word0 & 511U) is 0xe9 or 0xea or 0xfa => DppAdd,
            (Gfx10Encoding.Sop2, 0
                or 1
                or 3
                or 4
                or 5
                or 0xa
                or 0xb
                or 0x10
                or 0x12
                or 0x14
                or 0x16
                or 0x18
                or 0x1a
                or 0x1c
                or 0x17
                or 0x19
                or 0x1b
                or 0x1d
                or ScalarPairShift.Left
                or ScalarPairShift.LogicalRight
                or ScalarPairShift.ArithmeticRight
                or 0x20
                or 0x22
                or 0x26
                or 0x27
                or 0x28) => ScalarExtended,
            (Gfx10Encoding.Sop1, 5 or 6 or 7 or 8 or 9 or 10 or 0xb or 0x25 or 0x26 or 0x27) => ScalarExtended,
            (Gfx10Encoding.Sopk, 0 or >= 2 and <= 16) => ScalarExtended,
            (Gfx10Encoding.Sopc, >= 0 and <= 11) => ScalarExtended,
            (Gfx10Encoding.Sopp, 9) => BranchExecNonzero,
            (Gfx10Encoding.Vop2, 0x16 or 0x1c or 0x1d) => VectorExtended,
            (Gfx10Encoding.Vop3, 0x346 or 0x347 or 0x36f) => VectorExtended,
            (Gfx10Encoding.Sopp, 0x20)
                or (Gfx10Encoding.Sopp, 0x00)
                or (Gfx10Encoding.Sopp, 0x0C)
                or (Gfx10Encoding.Sopk, 0x17)
                or (Gfx10Encoding.Vop3, 0x180) => Ordering,
            (Gfx10Encoding.Sopp, 0x01) => End,
            (Gfx10Encoding.Sopp, 0x02) => Branch,
            (Gfx10Encoding.Sopp, 0x04) => BranchScalarFalse,
            (Gfx10Encoding.Sopp, 0x05) => BranchScalarTrue,
            (Gfx10Encoding.Sopp, 0x06) => BranchVectorZero,
            (Gfx10Encoding.Sopp, 0x07) => BranchVectorNonzero,
            (Gfx10Encoding.Sopp, 0x08) => BranchExecZero,
            (Gfx10Encoding.Sopp, 0x0A) => GroupBarrier,
            (Gfx10Encoding.Sop1, ReadProgramCounterOpcode) => ReadProgramCounter,
            (Gfx10Encoding.Sop1, SetProgramCounterOpcode) when instruction.Flow == Gfx10Flow.Jump => SetProgramCounter,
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
            (Gfx10Encoding.Smem, 0x02 or 0x03) => LoadTableDescriptor,
            (Gfx10Encoding.Smem, >= 0x08 and <= 0x0C) => LoadConstant,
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
            (Gfx10Encoding.Vop3, WriteLaneOpcode) => WriteLane,
            (Gfx10Encoding.Vop3, 0x365) => CountLowerLanes,
            (Gfx10Encoding.Vop3, 0x366) => CountUpperLanes,
            (Gfx10Encoding.Vop3, global::IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants.Vop3Or3Opcode or global::IraRationis.Shaders.Native.Constants.Gfx10IntegerVectorOpcodeConstants.Vop3Add3Opcode) => VectorExtended,
            (Gfx10Encoding.Vop3, 0xC1) or (Gfx10Encoding.Vopc, 0xD1) => CompareUnsignedLess,
            (Gfx10Encoding.Vop3, 0xC2) or (Gfx10Encoding.Vopc, 0xC2) or (Gfx10Encoding.Vopc, 0xD2) => CompareEqual,
            (Gfx10Encoding.Vop3, 0xC5) or (Gfx10Encoding.Vopc, 0xC5) or (Gfx10Encoding.Vopc, 0xD5) => CompareNotEqual,
            (Gfx10Encoding.Vop3, 0xC6) or (Gfx10Encoding.Vopc, 0xC6) or (Gfx10Encoding.Vopc, 0xD6) =>
                CompareUnsignedGreaterOrEqual,
            (Gfx10Encoding.Vopc, 0xC4) or (Gfx10Encoding.Vopc, 0xD4) => CompareUnsignedGreater,
            (Gfx10Encoding.Ds, 0x20) => AddLocalReturn,
            (Gfx10Encoding.Ds, 0x30) => CompareStoreLocalReturn,
            (Gfx10Encoding.Ds, 0x36) => ReadLocal,
            (Gfx10Encoding.Ds, 0x37) => ReadLocalPair,
            (Gfx10Encoding.Ds, 0x38) => ReadLocalStridedPair,
            (Gfx10Encoding.Ds, 0x0D) => WriteLocal,
            (Gfx10Encoding.Ds, 0x0E) => WriteLocalPair,
            (Gfx10Encoding.Ds, 0x0F) => WriteLocalStridedPair,
            (Gfx10Encoding.Mubuf, >= 0x0C and <= 0x0F) => LoadBuffer,
            (Gfx10Encoding.Mubuf, >= 0x1C and <= 0x1F) => StoreBuffer,
            (Gfx10Encoding.Mubuf, 0x30 or 0x32 or 0x33 or >= 0x35 and <= 0x3B) => AtomicBuffer,
            (Gfx10Encoding.Mimg, WorkgroupImageDecoder.LoadMipOpcode or WorkgroupImageDecoder.GetResourceInfoOpcode) =>
                ReadImage,
            (Gfx10Encoding.Vop1, 0) when instruction.Word0 == 0x7E000000 => Ordering,
            var _ => None
        };
    }
}
