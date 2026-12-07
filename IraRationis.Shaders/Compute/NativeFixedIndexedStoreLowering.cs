using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Compute;

public static partial class NativeBufferStoreCompiler
{
    private const int ComputeResourceControlOffset = 0x24;
    private const uint ComputeGroupXEnabled = 1U << 7;
    private const uint ComputeUserRegisterMask = 31;
    private const uint ComputeThreadIdMask = 3U << 11;
    private const uint ComputeLdsMask = 0x1FFU << 15;

    private enum FixedStoreScalarKind : byte
    {
        Unknown,
        Constant,
        Table,
        GroupX,
        Descriptor
    }

    private static bool TryReadFixedIndexedStore(
        NativeProgram program,
        out NativeBufferStorePlan plan)
    {
        plan = default;

        if (program.Stage != NativeShaderStage.Compute
            || program.LocalBytes != 0
            || program.Threads is not [32 or 64, 1, 1]
            || program.StageMetadata.Length < 0x34
            || program.VectorRegisters is 0 or > MaximumVectorRegisters
            || program.ScalarRegisters is 0 or > 101
            || program.Code.Length > MaximumCodeBytes
            || !Rdna2EntryPrelude.TrySkip(program.Code, out var preludeBytes))
        {
            return false;
        }

        var control = BinaryPrimitives.ReadUInt32LittleEndian(program.StageMetadata.AsSpan(ComputeResourceControlOffset));
        var groupRegister = (control >> 1) & ComputeUserRegisterMask;

        // The supported stage uses exactly one hardware thread-id component. Group X is
        // initialized immediately after user SGPRs, not at a guessed universal register.
        if ((control & ComputeGroupXEnabled) == 0
            || (control & (ComputeThreadIdMask | ComputeLdsMask)) != 0
            || groupRegister >= program.ScalarRegisters
            || BinaryPrimitives.ReadUInt32LittleEndian(program.StageMetadata.AsSpan(0x28)) != program.Threads[0]
            || BinaryPrimitives.ReadUInt32LittleEndian(program.StageMetadata.AsSpan(0x2C)) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(program.StageMetadata.AsSpan(0x30)) != 1)
        {
            return false;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);

        if (resources is not [var output]
            || output is not { Kind: UnorderedAccessKind, RootKind: BufferTableKind, DescriptorDwords: 4 }
            || output.UserData >= groupRegister
            || output.Slot > 63
            || output.TableDword % 8 != 0
            || output.TableDword > ScalarByteOffsetMask / sizeof(uint)
            || output.ShapeOrStride is < sizeof(uint) or > MaximumStructureStride
            || output.ShapeOrStride % sizeof(uint) != 0
            || !HasUniqueStoreRoot(output, roots))
        {
            return false;
        }

        var body = program.Code.AsSpan(preludeBytes);
        var instructions = Gfx10ControlFlow.Decode(body);

        if (instructions.Length < 5
            || instructions[^1].Word0 != EndProgram
            || !HasOnlyCodeEndPadding(body[instructions[^1].Next..]))
        {
            return false;
        }

        Span<FixedStoreScalarKind> kinds = stackalloc FixedStoreScalarKind[(int)program.ScalarRegisters];
        Span<uint> scalar = stackalloc uint[kinds.Length];
        Span<bool> scalarKnown = stackalloc bool[kinds.Length];
        Span<uint> vector = stackalloc uint[(int)program.VectorRegisters];
        kinds.Clear();
        scalarKnown.Clear();
        kinds[output.UserData] = FixedStoreScalarKind.Table;
        kinds[(int)groupRegister] = FixedStoreScalarKind.GroupX;
        var vectorKnown = 0U;
        var localThreadIdLive = true;
        var indexRegister = -1;
        var descriptorRegister = -1;
        var descriptorReady = false;
        var groupWidth = program.Threads[0];

        // Interpret a closed, straight-line instruction family. All address provenance and
        // data operands must be proved before accepting the single final memory effect.
        foreach (var instruction in instructions[..^2])
        {
            if (instruction.Flow != Gfx10Flow.Next)
            {
                return false;
            }

            if (instruction is { Encoding: Gfx10Encoding.Sop1, Bytes: 4 }
                && (instruction.Word0 & ScalarMoveMask) == ScalarMoveOpcode)
            {
                var destination = (int)((instruction.Word0 >> ScalarMoveDestinationShift) & ScalarRegisterMask);
                var selector = (int)(instruction.Word0 & ScalarMoveOperandMask);

                if (destination >= kinds.Length || kinds[destination] == FixedStoreScalarKind.Descriptor)
                {
                    return false;
                }

                if (selector < kinds.Length && kinds[selector] is FixedStoreScalarKind.Table or FixedStoreScalarKind.GroupX)
                {
                    kinds[destination] = kinds[selector];
                    scalarKnown[destination] = false;
                    continue;
                }
            }

            if (ScalarConstantInstruction.IsSupported(instruction))
            {
                if (!ScalarConstantInstruction.TryFold(instruction, scalar, scalarKnown, out var destination, out var constant)
                    || destination >= (uint)kinds.Length
                    || kinds[(int)destination] == FixedStoreScalarKind.Descriptor)
                {
                    return false;
                }

                kinds[(int)destination] = FixedStoreScalarKind.Constant;
                scalar[(int)destination] = constant;
                scalarKnown[(int)destination] = true;
                continue;
            }

            if (instruction is { Encoding: Gfx10Encoding.Smem, Opcode: 2, Bytes: 8 })
            {
                var table = (int)((instruction.Word0 & 0x3FU) * 2);
                var target = (int)((instruction.Word0 >> 6) & ScalarRegisterMask);

                if (descriptorRegister >= 0
                    || (instruction.Word0 & ~ScalarMemoryOperandMask) != LoadDescriptor
                    || table + 1 >= kinds.Length
                    || kinds[table] != FixedStoreScalarKind.Table
                    || !scalarKnown[table + 1] || scalar[table + 1] != 0
                    || instruction.Word1 >> 25 != NullScalarRegister
                    || (instruction.Word1 & 0x1E00000U) != 0
                    || (instruction.Word1 & ScalarByteOffsetMask) != output.TableDword * sizeof(uint)
                    || target % DescriptorRegisterWords != 0
                    || target + DescriptorRegisterWords > kinds.Length)
                {
                    return false;
                }

                descriptorRegister = target;
                kinds.Slice(target, DescriptorRegisterWords).Fill(FixedStoreScalarKind.Descriptor);
                scalarKnown.Slice(target, DescriptorRegisterWords).Clear();
                continue;
            }

            if (instruction is { Word0: WaitForScalarMemory, Bytes: 4 })
            {
                if (descriptorRegister < 0 || descriptorReady)
                {
                    return false;
                }

                descriptorReady = true;
                continue;
            }

            if (instruction is { Encoding: Gfx10Encoding.Vop3, Opcode: ShiftAddU32, Bytes: 8 })
            {
                var destination = (int)(instruction.Word0 & VectorRegisterMask);
                var groupSource = (int)(instruction.Word1 & VectorSourceMask);
                var shift = InlineZero + (uint)BitOperations.Log2(groupWidth);
                var expectedOperands = (uint)groupSource | (shift << 9) | (ThreadIdRegister << 18);

                if (indexRegister >= 0 || !localThreadIdLive || destination >= vector.Length
                    || groupSource >= kinds.Length || kinds[groupSource] != FixedStoreScalarKind.GroupX
                    || (instruction.Word0 & 0xFF00U) != 0 || instruction.Word1 != expectedOperands)
                {
                    return false;
                }

                indexRegister = destination;
                vectorKnown &= ~(1U << destination);
                localThreadIdLive &= destination != 0;
                continue;
            }

            if (!VectorIntegerInstruction.TryDecode(instruction, vector.Length, out var operation)
                || operation.Destination == indexRegister
                || !operation.TryFold(vector, vectorKnown, scalar, scalarKnown, out var value))
            {
                return false;
            }

            vector[operation.Destination] = value;
            vectorKnown |= 1U << operation.Destination;
            localThreadIdLive &= operation.Destination != 0;
        }

        var store = instructions[^2];
        var width = store.Opcode switch
        {
            StoreDword => 1,
            StoreDwordPair => 2,
            StoreDwordTriple => 3,
            StoreDwordQuad => 4,
            _ => 0
        };
        var first = (int)((store.Word1 >> 8) & VectorRegisterMask);

        if (!descriptorReady || indexRegister < 0 || width == 0
            || store is not { Encoding: Gfx10Encoding.Mubuf, Bytes: 8, Flow: Gfx10Flow.Next }
            || store.Word0 != (BufferInstruction | ((uint)store.Opcode << BufferOpcodeShift) | BufferIndexEnabled)
            || (store.Word1 & VectorRegisterMask) != (uint)indexRegister
            || store.Word1 >> 24 != InlineZero
            || ((store.Word1 >> 16) & VectorRegisterMask) * DescriptorRegisterWords != descriptorRegister
            || first + width > vector.Length
            || output.ShapeOrStride < (uint)width * sizeof(uint))
        {
            return false;
        }

        var required = ((1U << width) - 1U) << first;

        if ((vectorKnown & required) != required)
        {
            return false;
        }

        var effect = NativeScalarStore.FromWords(0, vector.Slice(first, width));
        plan = new NativeBufferStorePlan(output, true, false, width, effect.First, effect.Second, effect.Third, effect.Fourth)
        {
            Strided = true,
            FixedIndexedGroupWidth = groupWidth
        };
        return true;
    }
}
