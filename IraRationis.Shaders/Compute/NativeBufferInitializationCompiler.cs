// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

/// <summary>A proven full-buffer constant initialization plan, not a general compute interpreter.</summary>
public readonly record struct NativeBufferInitializationPlan(
    NativeResourceBinding Structured,
    NativeResourceBinding Scalar,
    uint FirstWord,
    uint SecondWord,
    uint ScalarWord)
{
    public const int ThreadsX = 64;
    public const int MaximumBytes = 65536;

    public bool TryGetByteCount(uint groupsX, uint groupsY, uint groupsZ, out int bytes)
    {
        bytes = 0;

        if (groupsY != 1 || groupsZ != 1 || groupsX == 0 || groupsX > MaximumBytes / (ThreadsX * 8))
        {
            return false;
        }

        bytes = checked((int)groupsX * ThreadsX * 8);

        return true;
    }

    public void FillStructured(Span<byte> output)
    {
        if (output.Length == 0 || (output.Length & 7) != 0 || output.Length > MaximumBytes)
        {
            throw new ArgumentException("Structured initialization extent is invalid.", nameof(output));
        }

        for (var offset = 0; offset < output.Length; offset += 8)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(output[offset..], FirstWord);
            BinaryPrimitives.WriteUInt32LittleEndian(output[(offset + 4)..], SecondWord);
        }
    }
}

/// <summary>Decodes a bounded RDNA2 instruction family into constant buffer stores. Unknown effects refuse.</summary>
public static class NativeBufferInitializationCompiler
{
    private const int MaximumContainerBytes = 65536;
    private const int MaximumCodeBytes = 4096;

    public static NativeBufferInitializationPlan? Translate(ReadOnlyMemory<byte> container)
    {
        if (container.Length is < 32 or > MaximumContainerBytes)
        {
            return null;
        }

        try
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(container));

            return programs is [var program] && TryDecode(program, out var plan) ? plan : null;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException
                                              or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    public static bool TryDecode(NativeProgram program, out NativeBufferInitializationPlan plan)
    {
        plan = default;

        if (program.Stage != NativeShaderStage.Compute || !program.Wave64 || program.LocalBytes != 0 ||
            program.VectorRegisters != 5 || program.ScalarRegisters != 12 || program.Threads is not [64, 1, 1] ||
            program.UsedResources.Length != 40 || program.RootLayout.Length != 500 ||
            program.Code.Length > MaximumCodeBytes || !Rdna2EntryPrelude.TrySkip(program.Code, out var cursor))
        {
            return false;
        }

        NativeResourceBinding[] resources;
        NativeRootBinding[] roots;

        try
        {
            resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
            roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (roots.Count(static root => root.Kind == 3) != 2 ||
            roots.Count(static root => root is
                { Kind: 5, TableDword: 0, ScalarRegisterCount: 1, Register: 0, UserData: 5, Slot: 0 }) != 1 ||
            roots.Count(static root => root is
                { Kind: 6, TableDword: 0, ScalarRegisterCount: 1, Register: 0, UserData: 6, Slot: 0 }) != 1 ||
            !FindBinding(resources, roots, 0, 8, out var structured) ||
            !FindBinding(resources, roots, 8, 4, out var scalar) || structured.Register == scalar.Register)
        {
            return false;
        }

        var code = program.Code.AsSpan();

        // Establish global invocation X and load the first descriptor. The instruction operands are
        // intentionally constrained; arbitrary register allocation, control flow and stores are not inferred.
        if (!Expect(code, ref cursor, 0xBE850380U) || // s_mov_b32 s5, 0
            !Expect(code, ref cursor, 0xD7460000U) || !Expect(code, ref cursor, 0x04010C07U) || // global X
            !Expect(code, ref cursor, 0xF4080002U) || !Expect(code, ref cursor, 0xFA000000U) ||
            !Expect(code, ref cursor, 0xBE88047EU) || // save EXEC
            !Expect(code, ref cursor, 0x7DA40080U) || // invocation zero
            !Take(code, ref cursor, out var branch) || (branch & 0xFFFF0000U) != 0xBF880000U)
        {
            return false;
        }

        var displacement = unchecked((short)(branch & 0xFFFFU));
        var restore = cursor + displacement * 4;

        if (displacement <= 0 || restore > code.Length - 4 ||
            !Expect(code, ref cursor, 0xF4080102U) || !Expect(code, ref cursor, 0xFA000020U) ||
            !ReadMove(code, ref cursor, 1, out var scalarValue) ||
            !ReadMove(code, ref cursor, 2, out var zero2) || zero2 != 0 ||
            !ReadMove(code, ref cursor, 3, out var zero3) || zero3 != 0 ||
            !ReadMove(code, ref cursor, 4, out var zero4) || zero4 != 0 ||
            !Expect(code, ref cursor, 0xBF8CC07FU) ||
            !Expect(code, ref cursor, 0xE01C0000U) || !Expect(code, ref cursor, 0x80010100U) ||
            cursor != restore || !Expect(code, ref cursor, 0xBEFE0408U) ||
            !ReadMove(code, ref cursor, 1, out var first) || !ReadMove(code, ref cursor, 2, out var second) ||
            !Expect(code, ref cursor, 0xBF8CC07FU) ||
            !Expect(code, ref cursor, 0xE0742000U) || !Expect(code, ref cursor, 0x80000100U) ||
            !Expect(code, ref cursor, 0xBF810000U))
        {
            return false;
        }

        while (cursor < code.Length)
        {
            if (!Expect(code, ref cursor, 0xBF9F0000U))
            {
                return false;
            }
        }

        plan = new NativeBufferInitializationPlan(structured, scalar, first, second, scalarValue);

        return true;
    }

    private static bool FindBinding(ReadOnlySpan<NativeResourceBinding> resources,
        ReadOnlySpan<NativeRootBinding> roots,
        uint tableDword, uint stride, out NativeResourceBinding binding)
    {
        binding = default;
        var count = 0;

        foreach (var candidate in resources)
        {
            if (candidate.Kind != 3 || candidate.RootKind != 3 || candidate.TableDword != tableDword ||
                candidate.ShapeOrStride != stride || candidate.DescriptorDwords != 4 || candidate.UserData != 4 ||
                candidate.Slot != 0)
            {
                continue;
            }

            binding = candidate;
            count++;
        }

        if (count != 1)
        {
            return false;
        }

        count = 0;

        foreach (var root in roots)
        {
            if (root.Kind == 3 && root.TableDword == tableDword)
            {
                if (root.ScalarRegisterCount != 1 || root.Register != binding.Register || root.UserData != 4
                    || root.Slot != 0)
                {
                    return false;
                }

                count++;
            }
        }

        return count == 1;
    }

    private static bool Take(ReadOnlySpan<byte> code, ref int cursor, out uint word)
    {
        word = 0;

        if (cursor < 0 || cursor > code.Length - 4)
        {
            return false;
        }

        word = BinaryPrimitives.ReadUInt32LittleEndian(code[cursor..]);
        cursor += 4;

        return true;
    }

    private static bool Expect(ReadOnlySpan<byte> code, ref int cursor, uint expected)
    {
        return Take(code, ref cursor, out var word) && word == expected;
    }

    private static bool ReadMove(ReadOnlySpan<byte> code, ref int cursor, uint destination, out uint value)
    {
        value = 0;

        if (!Take(code, ref cursor, out var word) ||
            (word & 0xFFFFFE00U) != (0x7E000200U | (destination << 17)))
        {
            return false;
        }

        var source = word & 511U;

        if (source is >= 128 and <= 192)
        {
            value = source - 128;

            return true;
        }

        if (source is >= 193 and <= 208)
        {
            value = unchecked((uint)(192 - (int)source));

            return true;
        }

        return source == 255 && Take(code, ref cursor, out value);
    }
}
