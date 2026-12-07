using System.Collections.Immutable;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Compute;

public static partial class NativeBufferStoreCompiler
{
    private const uint ScalarMoveOpcode = 0xBE800300;

    private const uint ScalarMoveOperandMask = 0xFFU;

    private const int ScalarMoveDestinationShift = 16;

    private const uint ScalarMoveMask = ~(ScalarMoveRegisterMask | ScalarMoveOperandMask);

    private const uint MaximumOrdinaryScalarRegister = 100;

    private const int DescriptorRegisterWords = 4;

    private const int MaximumScalarStoreWrites = 16;

    private const uint MaximumScalarStoreOffset = 4092;

    private const byte MaximumRootSlot = 63;

    private const uint RawStoreStride = 1;

    // A closed subset of GFX10: an explicitly relocated 32-bit descriptor table,
    // one descriptor load, constant SGPR/VGPR moves, and disjoint raw stores.
    // There are no branches, atomics, dynamic addresses, descriptor mutations or reads
    // of guest data except the proved descriptor load. Unknown effects refuse.
    private static bool TryReadScalarStoreSequence(
        NativeProgram program,
        ReadOnlySpan<Gfx10Instruction> instructions,
        ReadOnlySpan<byte> body,
        NativeResourceBinding output,
        out NativeBufferStorePlan plan)
    {
        plan = default(NativeBufferStorePlan);

        if (output is not { ShapeOrStride: RawStoreStride, TableDword: 0 }
            || output.UserData > MaximumOrdinaryScalarRegister
            || output.UserData >= program.ScalarRegisters
            || output.Slot > MaximumRootSlot
            || instructions.Length < 5)
        {
            return false;
        }

        var low = instructions[index: 0];
        var high = instructions[index: 1];
        var tableBase = (low.Word0 >> ScalarMoveDestinationShift) & ScalarRegisterMask;

        if (tableBase % 2 != 0
            || tableBase + 1 >= program.ScalarRegisters
            || tableBase + 1 > MaximumOrdinaryScalarRegister
            || !IsScalarMove(
                instruction: low,
                destination: tableBase,
                source: output.UserData)
            || !IsScalarMove(
                instruction: high,
                destination: tableBase + 1,
                source: InlineZero))
        {
            return false;
        }

        Span<uint> scalar = stackalloc uint[(int)MaximumOrdinaryScalarRegister + 1];
        Span<bool> scalarKnown = stackalloc bool[scalar.Length];
        scalarKnown.Clear();
        Span<uint> vector = stackalloc uint[(int)program.VectorRegisters];
        var vectorKnown = 0U;
        var descriptor = uint.MaxValue;
        var descriptorReady = false;
        var writes = ImmutableArray.CreateBuilder<NativeScalarStore>();
        var greatestEnd = 0U;

        foreach (var instruction in instructions[2..^1])
        {
            // The remainder of this path admits only unconditional, constant-data
            // stores and plain VALU; SCC has no observable consumer here. Refuse
            // unknown values and all descriptor/table writes, including aliases.
            if (ScalarConstantInstruction.IsSupported(instruction: instruction))
            {
                if (!ScalarConstantInstruction.TryFold(
                        instruction: instruction,
                        registers: scalar,
                        known: scalarKnown,
                        destination: out var destination,
                        result: out var constant)
                    || destination >= program.ScalarRegisters
                    || destination == tableBase
                    || destination == tableBase + 1
                    || (descriptor != uint.MaxValue
                        && destination >= descriptor
                        && destination - descriptor < DescriptorRegisterWords))
                {
                    return false;
                }

                scalar[index: (int)destination] = constant;
                scalarKnown[index: (int)destination] = true;

                continue;
            }

            if (instruction is { Encoding: Gfx10Encoding.Smem, Opcode: 2, Bytes: 8 })
            {
                var target = (instruction.Word0 >> 6) & ScalarRegisterMask;

                if (descriptor != uint.MaxValue
                    || writes.Count != 0
                    || (instruction.Word0 & ~ScalarMemoryOperandMask) != LoadDescriptor
                    || (instruction.Word0 & 0x3FU) * 2 != tableBase
                    || instruction.Word1 >> 25 != NullScalarRegister
                    || (instruction.Word1 & 0x1FFFFFFU) != 0
                    || target % DescriptorRegisterWords != 0
                    || target + DescriptorRegisterWords > program.ScalarRegisters
                    || target + DescriptorRegisterWords - 1 > MaximumOrdinaryScalarRegister)
                {
                    return false;
                }

                descriptor = target;

                scalarKnown
                    .Slice(
                        start: (int)target,
                        length: DescriptorRegisterWords)
                    .Clear();

                continue;
            }

            if (instruction is { Word0: WaitForScalarMemory, Bytes: 4 })
            {
                if (descriptor == uint.MaxValue || descriptorReady || writes.Count != 0)
                {
                    return false;
                }

                descriptorReady = true;

                continue;
            }

            if (VectorIntegerInstruction.TryDecode(
                    native: instruction,
                    vgprs: vector.Length,
                    instruction: out var operation))
            {
                if (!operation.TryFold(
                        registers: vector,
                        initialized: vectorKnown,
                        scalar: scalar,
                        scalarKnown: scalarKnown,
                        result: out var constant))
                {
                    return false;
                }

                vector[index: operation.Destination] = constant;
                vectorKnown |= 1U << operation.Destination;

                continue;
            }

            if (instruction is { Encoding: Gfx10Encoding.Vop1, Opcode: 1 })
            {
                var destination = (instruction.Word0 >> 17) & VectorRegisterMask;
                var source = instruction.Word0 & VectorSourceMask;

                if (destination >= program.VectorRegisters)
                {
                    return false;
                }

                if (instruction.Bytes == 4 && source < (uint)scalarKnown.Length && scalarKnown[index: (int)source])
                {
                    vector[index: (int)destination] = scalar[index: (int)source];
                }
                else if (TryReadInlineWord(
                             instruction: instruction,
                             body: body,
                             word: out var value))
                {
                    vector[index: (int)destination] = value;
                }
                else
                {
                    return false;
                }

                vectorKnown |= 1U << (int)destination;

                continue;
            }

            var width = instruction.Opcode switch
            {
                StoreDword => 1,
                StoreDwordPair => 2,
                StoreDwordTriple => 3,
                StoreDwordQuad => 4,
                var _ => 0
            };

            var offset = instruction.Word0 & BufferImmediateOffsetMask;
            var first = (int)((instruction.Word1 >> 8) & VectorRegisterMask);

            if (!descriptorReady
                || writes.Count >= MaximumScalarStoreWrites
                || width == 0
                || instruction is not { Encoding: Gfx10Encoding.Mubuf, Bytes: 8 }
                || (instruction.Word0 & ~BufferImmediateOffsetMask)
                != (BufferInstruction | ((uint)instruction.Opcode << BufferOpcodeShift))
                || (instruction.Word1 & VectorRegisterMask) != 0
                || instruction.Word1 >> 24 != InlineZero
                || ((instruction.Word1 >> 16) & VectorRegisterMask) * DescriptorRegisterWords != descriptor
                || offset % sizeof(uint) != 0
                || offset > MaximumScalarStoreOffset
                || first + width > vector.Length
                || (vectorKnown & (((1U << width) - 1) << first)) != ((1U << width) - 1) << first)
            {
                return false;
            }

            var values = vector.Slice(
                start: first,
                length: width);

            if (offset < greatestEnd)
            {
                return false;
            }

            // Snapshot each proved effect at its own instruction. Later ALU may
            // change the source registers without changing already recorded writes.
            var store = NativeScalarStore.FromWords(offset: offset, words: values);

            if (!store.TryGetEnd(out var end))
            {
                return false;
            }

            writes.Add(item: store);
            greatestEnd = end;
        }

        if (writes.Count == 0)
        {
            return false;
        }

        var firstStore = writes[index: 0];
        var offsets = ImmutableArray.CreateBuilder<uint>(initialCapacity: writes.Count);

        foreach (var store in writes)
        {
            offsets.Add(item: store.Offset);
        }

        plan = new NativeBufferStorePlan(
            Output: output,
            Indexed: false,
            Typed: false,
            WordsPerStore: firstStore.Width,
            First: firstStore.First,
            Second: firstStore.Second,
            Third: firstStore.Third,
            Fourth: firstStore.Fourth)
        {
            ByteOffset = firstStore.Offset,
            RelocatedScalarTable = true,
            ScalarStoreOffsets = offsets.MoveToImmutable(),
            ScalarStores = writes.ToImmutable()
        };

        return true;
    }

    private static bool IsScalarMove(
        Gfx10Instruction instruction,
        uint destination,
        uint source)
    {
        return instruction is { Encoding: Gfx10Encoding.Sop1, Bytes: 4 }
            && instruction.Word0 == (ScalarMoveOpcode | (destination << ScalarMoveDestinationShift) | source);
    }
}
