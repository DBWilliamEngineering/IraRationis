// /*
//  * @file IdentityImageCopyCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\IdentityImageCopyCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
        s: "050382BE800383BE040046D70606010401020CF4000000FA050046D70706050401000CF4200000FA"
        + "7FC08CBF081F00F004000200703F8CBF081F20F004000000000081BF");

    public static bool Matches(
        ReadOnlyMemory<byte> container)
    {
        try
        {
            var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));

            return MatchesPrograms(programs: programs);
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException)
        {
            return false;
        }
    }

    // Reuse already decoded programs during inventory and offline analysis.
    // This does not retain decompressed shader data or loosen the matching contract.
    public static bool MatchesPrograms(
        IReadOnlyList<NativeProgram> programs)
    {
        if (programs.Count != 1)
        {
            return false;
        }

        var program = programs[index: 0];

        if (program.Stage != NativeShaderStage.Compute
            || !program.Wave64
            || program.VectorRegisters != 6
            || program.ScalarRegisters != 18
            || program.LocalBytes != 0
            || program.Threads is not [8, 8, 1]
            || program.RootLayout.Length != 19 * 20
            || program.UsedResources.Length != 2 * 20
            || !Rdna2EntryPrelude.MatchesStraightLineBody(
                code: program.Code,
                expected: ExecutableBody))
        {
            return false;
        }

        // These are the two active resource references used by this program.
        // Do not infer identity semantics from the name or texture dimensions.
        return MatchResource(
                entry: program.UsedResources.AsSpan(
                    start: 0,
                    length: 20),
                kind: 0,
                offset: 0,
                register: 73)
            && MatchResource(
                entry: program.UsedResources.AsSpan(
                    start: 20,
                    length: 20),
                kind: 3,
                offset: 8,
                register: 6)
            && MatchRoot(
                entry: program.RootLayout.AsSpan(
                    start: 17 * 20,
                    length: 20),
                offset: 0,
                register: 73)
            && MatchRoot(
                entry: program.RootLayout.AsSpan(
                    start: 18 * 20,
                    length: 20),
                offset: 8,
                register: 6);
    }

    private static bool MatchResource(
        ReadOnlySpan<byte> entry,
        byte kind,
        uint offset,
        uint register)
    {
        return entry[index: 0] == kind
            && entry[index: 1] == 3
            && Word(
                entry: entry,
                offset: 4)
            == offset
            && Word(
                entry: entry,
                offset: 8)
            == register
            && Word(
                entry: entry,
                offset: 12)
            == 4
            && entry[index: 16] == 8
            && entry[index: 17] == 5
            && entry[index: 18] == 1;
    }

    private static bool MatchRoot(
        ReadOnlySpan<byte> entry,
        uint offset,
        uint register)
    {
        return Word(
                entry: entry,
                offset: 0)
            == 3
            && Word(
                entry: entry,
                offset: 4)
            == offset
            && Word(
                entry: entry,
                offset: 8)
            == 1
            && Word(
                entry: entry,
                offset: 12)
            == register
            && entry[index: 16] == 5
            && entry[index: 17] == 1;
    }

    private static uint Word(
        ReadOnlySpan<byte> entry,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: entry[offset..]);
    }
}
