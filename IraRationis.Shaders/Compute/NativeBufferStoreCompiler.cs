// /*
//  * @file NativeBufferStoreCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\NativeBufferStoreCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeBufferStoreCompiler.cs
 * @description Proves single-store GFX10 compute programs and lowers their constant buffer writes.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Compute;

public static partial class NativeBufferStoreCompiler
{
    public const int MaximumContainerBytes = 4096;

    private const int MaximumCodeBytes = 1024;

    private const int MaximumVectorRegisters = 32;

    private const int NativeBindingBytes = 20;

    private const uint BufferTableKind = 3;

    private const uint UnorderedAccessKind = 3;

    private const uint InlineConstantRootKind = 0;

    private const uint ConstantKind = 2;

    private const byte TableRootSlot = 0;

    private const byte TableUserDataRegister = 4;

    private const byte CountUserDataRegister = 5;

    private const uint ThreadGroupXRegister = 6;

    private const uint GroupWidthShift = 6;

    private const uint ThreadIdRegister = 256;

    private const uint InlineZero = 128;

    private const uint InlinePositiveLimit = 192;

    private const uint InlineNegativeLimit = 208;

    private const uint LiteralSelector = 255;

    private const uint NullScalarRegister = 125;

    private const uint ScalarRegisterMask = 127;

    private const uint VectorRegisterMask = 255;

    private const uint VectorSourceMask = 511;

    private const uint EndProgram = 0xBF810000;

    private const uint CodeEndPadding = 0xBF9F0000;

    private const uint MoveTableHighZero = 0xBE850380;

    private const uint WaitForScalarMemory = 0xBF8CC07F;

    private const uint LoadDescriptor = 0xF4080000;

    private const uint ScalarMemoryOperandMask = 0x1FFF;

    private const uint ScalarByteOffsetMask = 0x1FFFFF;

    private const uint BufferInstruction = 0xE0000000;

    private const uint BufferIndexEnabled = 0x2000;

    private const uint BufferOffsetEnabled = 0x1000;

    private const uint BufferImmediateOffsetMask = 0xFFF;

    private const uint MaximumStructureStride = 2048;

    private const uint ScalarMoveRegisterMask = 0x007F0000;

    private const uint MoveInlineCount = 0xBE800305;

    private const int MultiplyLowU32 = 0x169;

    private const int BufferOpcodeShift = 18;

    private const int FormattedStoreFour = 0x07;

    private const int StoreDword = 0x1C;

    private const int StoreDwordPair = 0x1D;

    private const int StoreDwordQuad = 0x1E;

    private const int StoreDwordTriple = 0x1F;

    private const int ShiftAddU32 = 0x346;

    private const int CompareExecGreaterU32 = 0xD4;

    private const int BranchExecZero = 0x08;

    public static NativeBufferStorePlan? Translate(
        ReadOnlyMemory<byte> container)
    {
        if (container.Length is < 32 or > MaximumContainerBytes)
        {
            return null;
        }

        try
        {
            var parsed = ShaderContainer.Parse(memory: container);
            var part = parsed.Part("DXIL");
            // Do not inflate non-compute native blobs during a corpus pass. The
            // native stage is independently checked after extraction.
            if (part is null || part.Data.Length < 24
                || (BinaryPrimitives.ReadUInt32LittleEndian(part.Data.Span) >> 16) != 5U
                || !part.Data.Span.Slice(8, 4).SequenceEqual("DXIL"u8))
            {
                return null;
            }
            var programs = NativeProgramReader.ReadPart(part.Data.Span);

            return programs is [var program]
                && TryDecode(
                    program: program,
                    plan: out var plan)
                    ? plan
                    : null;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or ArgumentException
                                              or OverflowException
                                              or NotSupportedException)
        {
            return null;
        }
    }

    public static bool TryDecode(
        NativeProgram program,
        out NativeBufferStorePlan plan)
    {
        plan = default(NativeBufferStorePlan);

        // Preserve the validated single-lane binding ABI when both semantic
        // decoders can represent the same instruction stream. In particular,
        // a direct descriptor-table program must not be reclassified as a
        // relocated table just because invocation metadata became available.
        var scalar = program.Threads is [1, 1, 1];
        if (scalar && TryDecodeLegacy(program, out plan))
        {
            return true;
        }

        // New invocation-aware lowering handles additional scalar and indexed
        // programs. It retains its own stricter relocated binding contract.
        if (program.Stage == NativeShaderStage.Compute && program.Threads is [> 0 and <= 1024, 1, 1])
        {
            try
            {
                if (TryReadFixedIndexedStore(program: program, plan: out plan))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or NotSupportedException
                                                  or ArgumentException
                                                  or OverflowException)
            {
                plan = default;
            }
        }

        return !scalar && TryDecodeLegacy(program, out plan);
    }

    private static bool TryDecodeLegacy(NativeProgram program, out NativeBufferStorePlan plan)
    {
        plan = default;
        if (program.Stage != NativeShaderStage.Compute
            || program.LocalBytes != 0
            || program.Threads is not [1 or NativeBufferStorePlan.IndexedGroupWidth, 1, 1]
            || (!program.Wave64 && program.Threads is not [1, 1, 1])
            || program.VectorRegisters is 0 or > MaximumVectorRegisters
            || program.Code.Length > MaximumCodeBytes
            || !Rdna2EntryPrelude.TrySkip(
                code: program.Code,
                offset: out var preludeBytes))
        {
            return false;
        }

        var indexed = program.Threads[0] == NativeBufferStorePlan.IndexedGroupWidth;

        if (!TryReadBindings(
                program: program,
                indexed: indexed,
                output: out var output))
        {
            return false;
        }

        var body = program.Code.AsSpan(start: preludeBytes);
        Gfx10Instruction[] instructions;

        try
        {
            instructions = Gfx10ControlFlow.Decode(code: body);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return false;
        }

        if (instructions.Length
            < (indexed
                ? 7
                : 4)
            || instructions[^1].Word0 != EndProgram
            || !HasOnlyCodeEndPadding(tail: body[instructions[^1].Next..]))
        {
            return false;
        }

        // One-lane programs may relocate their descriptor table and write several
        // disjoint offsets. The independent lowering proves every store effect.
        if (!indexed
            && TryReadScalarStoreSequence(
                program: program,
                instructions: instructions,
                body: body,
                output: output,
                plan: out plan))
        {
            return true;
        }

        if (output.UserData != TableUserDataRegister || output.Slot != TableRootSlot)
        {
            return false;
        }

        var begin = 0;
        var indexRegister = 0U;

        if (indexed)
        {
            if (!TryReadIndexGuard(
                    instructions: instructions,
                    indexRegister: out indexRegister)
                || indexRegister >= program.VectorRegisters)
            {
                return TryReadStridedStore(
                    program: program,
                    instructions: instructions,
                    body: body,
                    output: output,
                    plan: out plan);
            }

            begin = 3;
        }

        Span<uint> registers = stackalloc uint[(int)program.VectorRegisters];

        if (!TryReadStore(
                instructions: instructions.AsSpan(
                    start: begin,
                    length: instructions.Length - begin - 1),
                body: body,
                output: output,
                indexed: indexed,
                indexRegister: indexRegister,
                registers: registers,
                firstRegister: out var firstRegister,
                words: out var words,
                typed: out var typed))
        {
            return false;
        }

        var values = registers.Slice(
            start: firstRegister,
            length: words);

        if (typed && values.ContainsAnyExcept(value: 0U))
        {
            return false;
        }

        plan = new NativeBufferStorePlan(
            Output: output,
            Indexed: indexed,
            Typed: typed,
            WordsPerStore: typed
                ? 1
                : words,
            First: values[index: 0],
            Second: !typed && words > 1
                ? values[index: 1]
                : 0,
            Third: !typed && words > 2
                ? values[index: 2]
                : 0,
            Fourth: !typed && words > 3
                ? values[index: 3]
                : 0)
        {
            ByteOffset = instructions[^2].Word0 & BufferImmediateOffsetMask
        };

        return true;
    }

    private static bool TryReadBindings(
        NativeProgram program,
        bool indexed,
        out NativeResourceBinding output)
    {
        output = default(NativeResourceBinding);

        var expectedBytes = (indexed
                ? 2
                : 1)
            * NativeBindingBytes;

        if (program.UsedResources.Length != expectedBytes
            || (indexed
                ? program.RootLayout.Length != expectedBytes
                : program.RootLayout.Length < NativeBindingBytes
                || program.RootLayout.Length > 65536 * NativeBindingBytes
                || program.RootLayout.Length % NativeBindingBytes != 0))
        {
            return false;
        }

        try
        {
            var resources =
                NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);

            var roots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);

            output = resources[0];

            if (output is not
                {
                    Kind: UnorderedAccessKind, RootKind: BufferTableKind, TableDword: 0, DescriptorDwords: 4
                }
                || (indexed && (output.UserData != TableUserDataRegister || output.Slot != TableRootSlot))
                || (indexed && output.ShapeOrStride is not (1 or sizeof(uint)))
                || (output.ShapeOrStride != 1
                    && (output.ShapeOrStride is < sizeof(uint) or > MaximumStructureStride
                        || (output.ShapeOrStride & (sizeof(uint) - 1)) != 0))
                || (indexed
                    ? !MatchesRoot(
                        resource: output,
                        root: roots[0])
                    : !HasUniqueStoreRoot(
                        resource: output,
                        roots: roots)))
            {
                return false;
            }

            return !indexed
                || (resources[1] is
                    {
                        Kind: ConstantKind,
                        RootKind: InlineConstantRootKind,
                        TableDword: 0,
                        ShapeOrStride: 0,
                        DescriptorDwords: 4,
                        UserData: CountUserDataRegister,
                        Slot: NativeBufferStorePlan.CountRootSlot
                    }
                    && MatchesRoot(
                        resource: resources[1],
                        root: roots[1]));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    // Archive root metadata may describe unused entries. Only the exact live
    // resource selected by the straight-line store may be matched, once.
    private static bool HasUniqueStoreRoot(
        NativeResourceBinding resource,
        ReadOnlySpan<NativeRootBinding> roots)
    {
        var found = false;

        foreach (var root in roots)
        {
            if (root.Kind != resource.RootKind
                || root.UserData != resource.UserData
                || root.Slot != resource.Slot
                || root.TableDword != resource.TableDword)
            {
                continue;
            }

            if (found
                || !MatchesRoot(
                    resource: resource,
                    root: root))
            {
                return false;
            }

            found = true;
        }

        return found;
    }

    private static bool MatchesRoot(
        NativeResourceBinding resource,
        NativeRootBinding root)
    {
        return root.ScalarRegisterCount == 1
            && root.Kind == resource.RootKind
            && root.TableDword == resource.TableDword
            && root.Register == resource.Register
            && root.UserData == resource.UserData
            && root.Slot == resource.Slot;
    }

    private static bool TryReadIndexGuard(
        ReadOnlySpan<Gfx10Instruction> instructions,
        out uint indexRegister)
    {
        var index = instructions[index: 0];
        var compare = instructions[index: 1];
        var branch = instructions[index: 2];

        indexRegister = index.Word0 & VectorRegisterMask;

        const uint indexOperands =
            ThreadGroupXRegister | ((InlineZero + GroupWidthShift) << 9) | (ThreadIdRegister << 18);

        return index is { Encoding: Gfx10Encoding.Vop3, Opcode: ShiftAddU32, Bytes: 8 }
            && (index.Word0 & 0xFF00U) == 0
            && index.Word1 == indexOperands
            && compare is { Encoding: Gfx10Encoding.Vopc, Opcode: CompareExecGreaterU32, Bytes: 4 }
            && (compare.Word0 & 0x1FFFFU) == ((indexRegister << 9) | CountUserDataRegister)
            && branch is { Encoding: Gfx10Encoding.Sopp, Opcode: BranchExecZero }
            && branch.Target == instructions[^1].Offset;
    }

    // A straight-line, lane-indexed raw store with a proven scalar stride and constant data.
    // The program is selected by instruction semantics and bindings, never a container hash.
    // All arithmetic, descriptor bounds and overlap restrictions are validated before execution.
    private static bool TryReadStridedStore(
        NativeProgram program,
        ReadOnlySpan<Gfx10Instruction> instructions,
        ReadOnlySpan<byte> body,
        NativeResourceBinding output,
        out NativeBufferStorePlan plan)
    {
        plan = default(NativeBufferStorePlan);

        if (output.ShapeOrStride != 1 || instructions.Length < 8)
        {
            return false;
        }

        var strideCopy = instructions[index: 0];
        var tableHigh = instructions[index: 1];
        var index = instructions[index: 2];
        var load = instructions[index: 3];
        var strideRegister = (strideCopy.Word0 >> 16) & ScalarRegisterMask;
        var indexRegister = index.Word0 & VectorRegisterMask;
        var descriptorRegister = (load.Word0 >> 6) & ScalarRegisterMask;

        const uint indexOperands =
            ThreadGroupXRegister | ((InlineZero + GroupWidthShift) << 9) | (ThreadIdRegister << 18);

        if (strideCopy is not { Encoding: Gfx10Encoding.Sop1, Bytes: 4 }
            || (strideCopy.Word0 & ~ScalarMoveRegisterMask) != MoveInlineCount
            || strideRegister >= program.ScalarRegisters
            || strideRegister > 100
            || strideRegister is TableUserDataRegister or CountUserDataRegister or ThreadGroupXRegister
            || tableHigh is not { Word0: MoveTableHighZero, Bytes: 4 }
            || index is not { Encoding: Gfx10Encoding.Vop3, Opcode: ShiftAddU32, Bytes: 8 }
            || (index.Word0 & 0xFF00U) != 0
            || index.Word1 != indexOperands
            || indexRegister >= program.VectorRegisters
            || load is not { Encoding: Gfx10Encoding.Smem, Opcode: 2, Bytes: 8 }
            || (load.Word0 & ~ScalarMemoryOperandMask) != LoadDescriptor
            || (load.Word0 & 0x3FU) * 2 != TableUserDataRegister
            || load.Word1 >> 25 != NullScalarRegister
            || (load.Word1 & 0x1E00000U) != 0
            || (load.Word1 & ScalarByteOffsetMask) != output.TableDword * sizeof(uint)
            || descriptorRegister > 100
            || (descriptorRegister & 3U) != 0
            || descriptorRegister + 4 > program.ScalarRegisters
            || (strideRegister >= descriptorRegister && strideRegister < descriptorRegister + 4))
        {
            return false;
        }

        Span<uint> registers = stackalloc uint[(int)program.VectorRegisters];
        var initialized = 0U;
        var offsetRegister = uint.MaxValue;
        var descriptorReady = false;

        foreach (var instruction in instructions[4..^2])
        {
            if (instruction is { Encoding: Gfx10Encoding.Vop3, Opcode: MultiplyLowU32, Bytes: 8 })
            {
                var destination = instruction.Word0 & VectorRegisterMask;
                var vectorSource = ThreadIdRegister + indexRegister;
                var operands = strideRegister | (vectorSource << 9);
                var reversedOperands = vectorSource | (strideRegister << 9);

                if (offsetRegister != uint.MaxValue
                    || destination >= program.VectorRegisters
                    || (instruction.Word0 & 0xFF00U) != 0
                    || (instruction.Word1 != operands && instruction.Word1 != reversedOperands)
                    || (initialized & (1U << (int)indexRegister)) != 0)
                {
                    return false;
                }

                offsetRegister = destination;
                initialized &= ~(1U << (int)destination);

                continue;
            }

            if (instruction is { Word0: WaitForScalarMemory, Bytes: 4 } && !descriptorReady)
            {
                descriptorReady = true;

                continue;
            }

            if (VectorIntegerInstruction.TryDecode(
                    native: instruction,
                    vgprs: registers.Length,
                    instruction: out var operation))
            {
                var destination = (uint)operation.Destination;

                if (destination == offsetRegister
                    || (offsetRegister == uint.MaxValue && destination == indexRegister)
                    || !operation.TryFold(
                        registers: registers,
                        initialized: initialized,
                        result: out var constant))
                {
                    return false;
                }

                registers[index: operation.Destination] = constant;
                initialized |= 1U << operation.Destination;

                continue;
            }

            var register = (instruction.Word0 >> 17) & VectorRegisterMask;

            if (instruction is not { Encoding: Gfx10Encoding.Vop1, Opcode: 1 }
                || register >= program.VectorRegisters
                || register == offsetRegister
                || (offsetRegister == uint.MaxValue && register == indexRegister)
                || !TryReadInlineWord(
                    instruction: instruction,
                    body: body,
                    word: out var value))
            {
                return false;
            }

            registers[index: (int)register] = value;
            initialized |= 1U << (int)register;
        }

        var store = instructions[^2];
        var first = (int)((store.Word1 >> 8) & VectorRegisterMask);

        var words = store.Opcode switch
        {
            StoreDword => 1,
            StoreDwordPair => 2,
            StoreDwordTriple => 3,
            StoreDwordQuad => 4,
            var _ => 0
        };

        if (!descriptorReady
            || offsetRegister == uint.MaxValue
            || words == 0
            || store is not { Encoding: Gfx10Encoding.Mubuf, Bytes: 8 }
            || store.Word0 != (BufferInstruction | ((uint)store.Opcode << BufferOpcodeShift) | BufferOffsetEnabled)
            || (store.Word1 & VectorRegisterMask) != offsetRegister
            || store.Word1 >> 24 != InlineZero
            || ((store.Word1 >> 16) & VectorRegisterMask) * 4 != descriptorRegister
            || first + words > registers.Length)
        {
            return false;
        }

        var required = ((1U << words) - 1) << first;

        if ((initialized & required) != required)
        {
            return false;
        }

        var values = registers.Slice(
            start: first,
            length: words);

        plan = new NativeBufferStorePlan(
            Output: output,
            Indexed: true,
            Typed: false,
            WordsPerStore: words,
            First: values[index: 0],
            Second: words > 1
                ? values[index: 1]
                : 0,
            Third: words > 2
                ? values[index: 2]
                : 0,
            Fourth: words > 3
                ? values[index: 3]
                : 0)
        {
            Strided = true
        };

        return true;
    }

    private static bool TryReadStore(
        ReadOnlySpan<Gfx10Instruction> instructions,
        ReadOnlySpan<byte> body,
        NativeResourceBinding output,
        bool indexed,
        uint indexRegister,
        Span<uint> registers,
        out int firstRegister,
        out int words,
        out bool typed)
    {
        firstRegister = 0;
        words = 0;
        typed = false;

        var tableReady = false;
        var descriptorReady = false;
        var descriptorRegister = -1;
        var initializedRegisters = 0U;

        foreach (var instruction in instructions[..^1])
        {
            if (VectorIntegerInstruction.TryDecode(
                    native: instruction,
                    vgprs: registers.Length,
                    instruction: out var operation))
            {
                if ((indexed && (uint)operation.Destination == indexRegister)
                    || !operation.TryFold(
                        registers: registers,
                        initialized: initializedRegisters,
                        result: out var constant))
                {
                    return false;
                }

                registers[index: operation.Destination] = constant;
                initializedRegisters |= 1U << operation.Destination;

                continue;
            }

            switch (instruction)
            {
                case { Word0: MoveTableHighZero, Bytes: 4 } when !tableReady:

                    tableReady = true;

                    break;

                case { Encoding: Gfx10Encoding.Smem, Opcode: 2, Bytes: 8 } when tableReady && descriptorRegister < 0:

                    if ((instruction.Word0 & ~ScalarMemoryOperandMask) != LoadDescriptor
                        || (instruction.Word0 & 0x3FU) * 2 != TableUserDataRegister
                        || instruction.Word1 >> 25 != NullScalarRegister
                        || (instruction.Word1 & ScalarByteOffsetMask) != output.TableDword * sizeof(uint)
                        || (instruction.Word1 & 0x1E00000U) != 0)
                    {
                        return false;
                    }

                    descriptorRegister = (int)((instruction.Word0 >> 6) & ScalarRegisterMask);

                    if (descriptorRegister > 100)
                    {
                        return false;
                    }

                    break;

                case { Encoding: Gfx10Encoding.Vop1, Opcode: 1 }:

                    var register = (instruction.Word0 >> 17) & VectorRegisterMask;

                    if (register >= registers.Length
                        || (indexed && register == indexRegister)
                        || !TryReadInlineWord(
                            instruction: instruction,
                            body: body,
                            word: out var value))
                    {
                        return false;
                    }

                    registers[index: (int)register] = value;
                    initializedRegisters |= 1U << (int)register;

                    break;

                case { Word0: WaitForScalarMemory, Bytes: 4 } when descriptorRegister >= 0:

                    descriptorReady = true;

                    break;

                default:

                    return false;
            }
        }

        var store = instructions[^1];

        var expectedAddressFlags = indexed
            ? BufferIndexEnabled
            : 0U;

        var byteOffset = store.Word0 & BufferImmediateOffsetMask;

        firstRegister = (int)((store.Word1 >> 8) & VectorRegisterMask);
        typed = store.Opcode == FormattedStoreFour && output.ShapeOrStride == sizeof(uint);

        words = typed
            ? 4
            : store.Opcode switch
            {
                StoreDword => 1,
                StoreDwordPair => 2,
                StoreDwordTriple => 3,
                StoreDwordQuad => 4,
                var _ => 0
            };

        if (!descriptorReady
            || store is not { Encoding: Gfx10Encoding.Mubuf, Bytes: 8 }
            || (store.Word0 & ~BufferImmediateOffsetMask)
            != (BufferInstruction | ((uint)store.Opcode << BufferOpcodeShift) | expectedAddressFlags)
            || (store.Word1 & VectorRegisterMask) != indexRegister
            || store.Word1 >> 24 != InlineZero
            || ((store.Word1 >> 16) & VectorRegisterMask) * 4 != descriptorRegister
            || words == 0
            || (byteOffset & (sizeof(uint) - 1)) != 0
            || ((typed || indexed) && byteOffset != 0)
            || (!typed
                && (indexed
                    || (output.ShapeOrStride != 1 && byteOffset + (uint)words * sizeof(uint) > output.ShapeOrStride)))
            || firstRegister + words > registers.Length)
        {
            return false;
        }

        var required = ((1U << words) - 1) << firstRegister;

        return (initializedRegisters & required) == required;
    }

    private static bool TryReadInlineWord(
        Gfx10Instruction instruction,
        ReadOnlySpan<byte> body,
        out uint word)
    {
        var selector = instruction.Word0 & VectorSourceMask;
        word = 0;

        if (instruction.Bytes == 8 && selector == LiteralSelector)
        {
            word =
                BinaryPrimitives.ReadUInt32LittleEndian(source: body[(instruction.Offset + sizeof(uint))..]);

            return true;
        }

        if (instruction.Bytes != 4 || selector is < InlineZero or > InlineNegativeLimit)
        {
            return false;
        }

        word =
            selector <= InlinePositiveLimit
                ? selector - InlineZero
                : unchecked(InlinePositiveLimit - selector);

        return true;
    }

    private static bool HasOnlyCodeEndPadding(
        ReadOnlySpan<byte> tail)
    {
        foreach (var word in MemoryMarshal.Cast<byte, uint>(span: tail))
        {
            if (word != CodeEndPadding)
            {
                return false;
            }
        }

        return true;
    }
}
