// /*
//  * @file SeparableFilterCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\SeparableFilter\SeparableFilterCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file SeparableFilterCompiler.cs
 * @description Proves the bindings and scalar control flow of bounded native texture filters.
 * @author Damon William
 * @date 2026-12-04
 * @details Separates scalar loop and descriptor proof from vector lowering into host shader source.
 */

using System.Runtime.InteropServices;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Raster.SeparableFilter.Models;

namespace IraRationis.Shaders.Raster.SeparableFilter;

public static class SeparableFilterCompiler
{
    public const int MaximumContainerBytes = 4096;

    private const int MaximumPixelCodeBytes = 1024;

    private const int MaximumVectorRegisters = 32;

    private const int CountGuardIndex = 9;

    private const uint WaitForScalarLoads = 0xBF8CC07F;

    private const uint SetSamplerClamp = 0xB0000092;

    private const uint CompareTapIndexAndCount = 0xBF061514;

    private const uint ScaleTapIndexInSamplerRegister = 0x8F008314;

    private const uint ScaleTapIndexInBufferRegister = 0x8F108314;

    private const uint IncrementTapIndex = 0x81148114;

    private const uint LoadTapPair = 0xF4240406;

    public static bool MatchesVertex(
        NativeProgram program)
    {
        // SV_VertexID selects the two UV bits. FMA maps them into clip space and exports PARAM0.
        ReadOnlySpan<uint> fullscreenUvTriangle =
        [
            0x34020081, 0x36000082, 0x7E040280, 0x7E0A02F2, 0x36020282, 0x7E002300, 0x7E0E2301,
            0xD54B0003, 0x03CDE900, 0xD54B0004, 0x03C9EB07,
            0xF80008CF, 0x05020403, 0xF800020F, 0x05020700, 0xBF810000
        ];

        return program.Stage == NativeShaderStage.Vertex
            && program.UsedResources.Length == 0
            && program.LocalBytes == 0
            && Rdna2EntryPrelude.MatchesStraightLineBody(
                code: program.Code,
                expected: MemoryMarshal.AsBytes(span: fullscreenUvTriangle));
    }

    public static SeparableFilterProgram? Translate(
        NativeProgram program)
    {
        if (program.Stage != NativeShaderStage.Pixel
            || !program.Wave64
            || program.LocalBytes != 0
            || program.Code.Length > MaximumPixelCodeBytes
            || program.VectorRegisters is 0 or > MaximumVectorRegisters
            || !Rdna2EntryPrelude.TrySkip(
                code: program.Code,
                offset: out var preludeBytes))
        {
            return null;
        }

        try
        {
            var bindings = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);

            if (!MatchesBindings(bindings: bindings))
            {
                return null;
            }

            var code = program.Code.AsSpan(start: preludeBytes);
            var instructions = Gfx10ControlFlow.Decode(code: code);

            if (!TryReadCountGuard(
                    instructions: instructions,
                    limit: out var limit)
                || !HasEndPadding(
                    code: code,
                    instructions: instructions))
            {
                return null;
            }

            var guard = instructions[CountGuardIndex];

            var emptyStart = Array.FindIndex(
                array: instructions,
                match: instruction => instruction.Offset == guard.Target);

            if (emptyStart <= CountGuardIndex + 2
                || instructions[emptyStart - 1] is not
                    { Encoding: Gfx10Encoding.Sopp, Opcode: 2, Flow: Gfx10Flow.Jump } exit
                || instructions[emptyStart - 2] is not
                    { Encoding: Gfx10Encoding.Sopp, Opcode: 4, Flow: Gfx10Flow.Conditional } loopBranch)
            {
                return null;
            }

            var loopStart = Array.FindIndex(
                array: instructions,
                match: instruction => instruction.Offset == loopBranch.Target);

            var tailStart = Array.FindIndex(
                array: instructions,
                match: instruction => instruction.Offset == exit.Target);

            if (loopStart <= CountGuardIndex + 1
                || loopStart >= emptyStart - 2
                || tailStart <= emptyStart
                || tailStart >= instructions.Length - 1)
            {
                return null;
            }

            var prepare = instructions.AsSpan(
                start: CountGuardIndex + 1,
                length: loopStart - CountGuardIndex - 1);

            var loop = instructions.AsSpan(
                start: loopStart,
                length: emptyStart - 2 - loopStart);

            var empty = instructions.AsSpan(
                start: emptyStart,
                length: tailStart - emptyStart);

            var tail = instructions.AsSpan(
                start: tailStart,
                length: instructions.Length - tailStart - 1);

            if (!TryReadLoopSetup(
                    setup: prepare,
                    stepOffset: out var stepOffset,
                    samplerSet: out var samplerSet)
                || !TryGetVectorLoop(
                    body: loop,
                    samplerSet: samplerSet,
                    vectors: out var vectorLoop)
                || SeparableFilterVectorLowering.Emit(
                        registers: (int)program.VectorRegisters,
                        prepare: prepare,
                        loop: vectorLoop,
                        empty: empty,
                        tail: tail) is
                    not { } pixel)
            {
                return null;
            }

            return new SeparableFilterProgram(
                Taps: bindings[1],
                Image: bindings[2],
                Parameters: bindings[3],
                StepOffset: stepOffset,
                TapLimit: limit,
                PixelSource: pixel);
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or ArgumentException
                                              or OverflowException
                                              or NotSupportedException)
        {
            return null;
        }
    }

    private static bool MatchesBindings(
        ReadOnlySpan<NativeResourceBinding> bindings)
    {
        // Native table DWORDs are independent of the desktop-visible root signature.
        return bindings is
        [
            { Kind: 1, RootKind: 4, DescriptorDwords: 4 },
            { Kind: 0, RootKind: 3, TableDword: 0, ShapeOrStride: 8, DescriptorDwords: 4, UserData: 8, Slot: 0 },
            { Kind: 0, RootKind: 3, TableDword: 8, ShapeOrStride: 4, DescriptorDwords: 8, UserData: 8, Slot: 0 },
            { Kind: 2, RootKind: 3, TableDword: 16, ShapeOrStride: 0, DescriptorDwords: 4, UserData: 8, Slot: 0 }
        ];
    }

    private static bool TryReadCountGuard(
        ReadOnlySpan<Gfx10Instruction> instructions,
        out int limit)
    {
        limit = 0;

        if (instructions.Length <= CountGuardIndex
            || instructions[..(CountGuardIndex + 1)] is not
            [
                { Word0: 0xBE820309 }, { Word0: 0xBE890380 }, { Word0: 0xBE940380 },
                { Word0: 0xF4080404, Word1: 0xFA000040 }, { Word0: WaitForScalarLoads },
                { Word0: 0xF4200008, Word1: 0xFA000008 }, { Word0: WaitForScalarLoads },
                { Word0: 0x8315FF00, Word1: >= 1 and <= SeparableFilterProgram.MaximumTaps } clamp,
                { Word0: 0xBF048115 }, { Encoding: Gfx10Encoding.Sopp, Opcode: 5, Flow: Gfx10Flow.Conditional }
            ])
        {
            return false;
        }

        limit = (int)clamp.Word1;

        return true;
    }

    private static bool TryReadLoopSetup(
        ReadOnlySpan<Gfx10Instruction> setup,
        out int stepOffset,
        out bool samplerSet)
    {
        stepOffset = 0;
        samplerSet = false;

        if (setup.Length < 5
            || setup[..5] is not
            [
                { Word0: 0xF4200008, Word1: 0xFA000078 }, { Word0: 0xF4080304, Word1: 0xFA000000 },
                { Word0: 0xF40C0104, Word1: 0xFA000020 },
                { Word0: 0xF4200588, Word1: 0xFA000000 or 0xFA000004 } step,
                { Word0: 0xBEFC0302 }
            ])
        {
            return false;
        }

        Span<Gfx10Instruction> scalar = stackalloc Gfx10Instruction[5];
        var count = 0;

        foreach (var instruction in setup[5..])
        {
            if (instruction.Encoding is Gfx10Encoding.Vop1 or Gfx10Encoding.Vintrp)
            {
                continue;
            }

            if (count == scalar.Length)
            {
                return false;
            }

            scalar[index: count++] = instruction;
        }

        // Clamp-to-edge on both axes, bilinear XY, point mip selection and LOD interval [0, 12].
        if (scalar[..count] is not
            [
                { Word0: 0xBE8103FF, Word1: 0x00C00000 }, { Word0: 0xBE8203FF, Word1: 0x14500000 },
                { Word0: 0xBE830380 }, { Word0: WaitForScalarLoads }, ..
            ]
            || (count == 5 && scalar[index: 4].Word0 != SetSamplerClamp))
        {
            return false;
        }

        stepOffset = (int)(step.Word1 & 4);
        samplerSet = count == 5;

        return true;
    }

    private static bool TryGetVectorLoop(
        ReadOnlySpan<Gfx10Instruction> body,
        bool samplerSet,
        out ReadOnlySpan<Gfx10Instruction> vectors)
    {
        vectors = default(ReadOnlySpan<Gfx10Instruction>);

        var scalarCount = samplerSet
            ? 5
            : 6;

        if (body.Length <= scalarCount || body[^1].Flow != Gfx10Flow.Next)
        {
            return false;
        }

        var prefix = body[..scalarCount];

        var matches = samplerSet
            ? prefix is
            [
                { Word0: ScaleTapIndexInBufferRegister }, { Word0: IncrementTapIndex },
                { Word0: LoadTapPair, Word1: 0x20000000 }, { Word0: CompareTapIndexAndCount },
                { Word0: WaitForScalarLoads }
            ]
            : prefix is
            [
                { Word0: ScaleTapIndexInSamplerRegister }, { Word0: IncrementTapIndex },
                { Word0: LoadTapPair, Word1: 0 }, { Word0: SetSamplerClamp },
                { Word0: CompareTapIndexAndCount }, { Word0: WaitForScalarLoads }
            ];

        if (!matches)
        {
            return false;
        }

        vectors = body[scalarCount..];

        return true;
    }

    private static bool HasEndPadding(
        ReadOnlySpan<byte> code,
        ReadOnlySpan<Gfx10Instruction> instructions)
    {
        if (instructions.IsEmpty || instructions[^1].Word0 != 0xBF810000)
        {
            return false;
        }

        return !MemoryMarshal
            .Cast<byte, uint>(span: code[instructions[^1].Next..])
            .ContainsAnyExcept(value: 0xBF9F0000U);
    }
}
