using System.Collections.Immutable;
using System.Numerics;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Compute;

public static partial class NativeBufferStoreCompiler
{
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
            || program.Threads is not [var groupWidth, 1, 1]
            || groupWidth is 0 or > 1024 || !BitOperations.IsPow2(groupWidth)
            || program.StageMetadata.Length < 0x34
            || program.VectorRegisters is 0 or > MaximumVectorRegisters
            || program.ScalarRegisters is 0 or > 101
            || program.Code.Length > MaximumCodeBytes
            || !Rdna2EntryPrelude.TrySkip(program.Code, out var preludeBytes))
        {
            return false;
        }

        // Shared hardware invocation ABI; do not guess SGPR locations from dispatch width.
        var indexed = groupWidth != 1;
        if (!NativeComputeInvocation.TryRead(program, out var invocation)
            || (indexed && invocation.GroupX < 0) || invocation.ThreadIdComponents != 1 || invocation.LocalBytes != 0)
        {
            return false;
        }

        var groupRegister = invocation.GroupX;

        var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);

        if (resources is not [var output]
            || output is not { Kind: UnorderedAccessKind, RootKind: BufferTableKind, DescriptorDwords: 4 }
            || output.UserData >= invocation.UserScalarCount
            || output.UserData >= program.ScalarRegisters
            || output.Slot > 63
            || output.TableDword % 8 != 0
            || output.TableDword > ScalarByteOffsetMask / sizeof(uint)
            || (output.ShapeOrStride == 1 ? indexed :
                output.ShapeOrStride is < sizeof(uint) or > MaximumStructureStride
                || output.ShapeOrStride % sizeof(uint) != 0)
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
        if (groupRegister >= 0)
        {
            kinds[groupRegister] = FixedStoreScalarKind.GroupX;
        }
        var vectorKnown = 0U;
        var localThreadIdLive = true;
        var indexRegister = -1;
        var descriptorRegister = -1;
        var descriptorReady = false;
        var stores = ImmutableArray.CreateBuilder<NativeScalarStore>();
        var end = 0U;

        // Prove every memory effect in instruction order. The record stride and all
        // writes are immutable, and no read, barrier, branch or overlapping effect is admitted.
        foreach (var instruction in instructions.AsSpan()[..^1])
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

            if (indexed && instruction is { Encoding: Gfx10Encoding.Vop3, Opcode: ShiftAddU32, Bytes: 8 })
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

            if (instruction.Encoding == Gfx10Encoding.Mubuf)
            {
                if (!descriptorReady || (indexed && indexRegister < 0)
                    || stores.Count >= NativeScalarStore.MaximumStores
                    || !TryReadStructuredStoreEffect(instruction, output.ShapeOrStride == 1 ? NativeScalarStore.MaximumOffset + 4U * sizeof(uint) : output.ShapeOrStride,
                        indexed, indexRegister, descriptorRegister, vector, vectorKnown,
                        end, out var effect, out end))
                {
                    return false;
                }
                stores.Add(effect);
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

        if (stores.Count == 0)
        {
            return false;
        }

        var first = stores[0];
        if (output.ShapeOrStride == 1)
        {
            var offsets = ImmutableArray.CreateBuilder<uint>(stores.Count);
            foreach (var store in stores)
            {
                offsets.Add(store.Offset);
            }
            plan = new NativeBufferStorePlan(output, false, false, first.Width,
                first.First, first.Second, first.Third, first.Fourth)
            {
                RelocatedScalarTable = true,
                ByteOffset = first.Offset,
                ScalarStores = stores.ToImmutable(),
                ScalarStoreOffsets = offsets.MoveToImmutable()
            };
            return true;
        }
        plan = new NativeBufferStorePlan(output, indexed, false, first.Width,
            first.First, first.Second, first.Third, first.Fourth)
        {
            Strided = indexed,
            FixedIndexedGroupWidth = indexed ? groupWidth : 0,
            ByteOffset = first.Offset,
            RecordStores = stores.ToImmutable()
        };
        return true;
    }

    private static bool TryReadStructuredStoreEffect(Gfx10Instruction store, uint stride,
        bool indexed, int indexRegister, int descriptorRegister, ReadOnlySpan<uint> vector,
        uint vectorKnown, uint previousEnd, out NativeScalarStore effect, out uint end)
    {
        effect = default;
        end = 0;
        var width = store.Opcode switch
        {
            StoreDword => 1,
            StoreDwordPair => 2,
            StoreDwordTriple => 3,
            StoreDwordQuad => 4,
            _ => 0
        };
        var first = (int)((store.Word1 >> 8) & VectorRegisterMask);
        var offset = store.Word0 & BufferImmediateOffsetMask;
        var expectedAddress = indexed ? BufferIndexEnabled : 0U;
        if (width == 0 || store is not { Encoding: Gfx10Encoding.Mubuf, Bytes: 8, Flow: Gfx10Flow.Next }
            || (store.Word0 & ~BufferImmediateOffsetMask) !=
                (BufferInstruction | ((uint)store.Opcode << BufferOpcodeShift) | expectedAddress)
            || (store.Word1 & VectorRegisterMask) != (indexed ? (uint)indexRegister : 0U)
            || store.Word1 >> 24 != InlineZero
            || ((store.Word1 >> 16) & VectorRegisterMask) * DescriptorRegisterWords != descriptorRegister
            || first + width > vector.Length || offset < previousEnd || offset % sizeof(uint) != 0
            || (ulong)offset + (uint)width * sizeof(uint) > stride)
        {
            return false;
        }
        var required = ((1U << width) - 1U) << first;
        if ((vectorKnown & required) != required)
        {
            return false;
        }
        effect = NativeScalarStore.FromWords(offset, vector.Slice(first, width));
        return effect.TryGetEnd(out end);
    }
}
