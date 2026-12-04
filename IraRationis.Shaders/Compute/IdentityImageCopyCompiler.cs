// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

/// <summary>Bounded semantic lowering for the proven RDNA2 image-load/store program.</summary>
public static class IdentityImageCopyCompiler
{
    public const uint ThreadsX = 8;
    public const uint ThreadsY = 8;
    // Exact executable body of the validated 8x8 image load/store family. The inert entry
    // identity words and trailing code-end padding are not part of its operation semantics.
    private static readonly byte[] ExecutableBody = Convert.FromHexString(
        "050382BE800383BE040046D70606010401020CF4000000FA050046D70706050401000CF4200000FA" +
        "7FC08CBF081F00F004000200703F8CBF081F20F004000000000081BF");

    public static bool Matches(ReadOnlyMemory<byte> container)
    {
        try
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(container));

            return MatchesPrograms(programs);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException or
                                              NotSupportedException or OverflowException)
        {
            return false;
        }
    }

    // Reuse already decoded programs during inventory and offline analysis.
    // This does not retain decompressed shader data or loosen the matching contract.
    public static bool MatchesPrograms(IReadOnlyList<NativeProgram> programs)
    {
        if (programs.Count != 1)
        {
            return false;
        }

        var program = programs[0];

        if (program.Stage != NativeShaderStage.Compute || !program.Wave64 ||
            program.VectorRegisters != 6 || program.ScalarRegisters != 18 || program.LocalBytes != 0 ||
            program.Threads is not [8, 8, 1] ||
            program.RootLayout.Length != 19 * 20 || program.UsedResources.Length != 2 * 20 ||
            !Rdna2EntryPrelude.MatchesStraightLineBody(program.Code, ExecutableBody))
        {
            return false;
        }

        // These are the two active resource references used by this program.
        // Do not infer identity semantics from the name or texture dimensions.
        return MatchResource(program.UsedResources.AsSpan(0, 20), 0, 0, 73) &&
               MatchResource(program.UsedResources.AsSpan(20, 20), 3, 8, 6) &&
               MatchRoot(program.RootLayout.AsSpan(17 * 20, 20), 0, 73) &&
               MatchRoot(program.RootLayout.AsSpan(18 * 20, 20), 8, 6);
    }

    private static bool MatchResource(ReadOnlySpan<byte> entry, byte kind, uint offset, uint register)
    {
        return entry[0] == kind && entry[1] == 3 && Word(entry, 4) == offset && Word(entry, 8) == register &&
               Word(entry, 12) == 4 && entry[16] == 8 && entry[17] == 5 && entry[18] == 1;
    }

    private static bool MatchRoot(ReadOnlySpan<byte> entry, uint offset, uint register)
    {
        return Word(entry, 0) == 3 && Word(entry, 4) == offset && Word(entry, 8) == 1 &&
               Word(entry, 12) == register && entry[16] == 5 && entry[17] == 1;
    }

    private static uint Word(ReadOnlySpan<byte> entry, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(entry[offset..]);
    }
}
