/*
 * Offline DGTE reference admission audit. Does not admit production dispatch.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Compute.Workgroups;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Cli.Commands;

internal static class ComputeWorkgroupAudit
{
    private const int MaximumThreads = 1024;
    private const int WaveWidth = NativeBufferWorkgroupProgram.LanesPerWave;

    internal static void WriteHeader(TextWriter output)
    {
        output.WriteLine("shader\troot\tstatus\twave\tthreads\tvgpr\tsgpr\tlocalBytes\tcodeBytes\tstrictReason\tfiniteReason");
    }

    internal static void Write(TextWriter output, string shader, string root, byte[] container)
    {
        NativeProgram? program = null;
        try
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(container));
            if (programs is not [var candidate] || candidate.Stage != NativeShaderStage.Compute)
            {
                WriteRow(output, shader, root, null, "stage-refused", "Expected one native compute program", "");
                return;
            }

            program = candidate;
            if (!program.Wave64)
            {
                WriteRow(output, shader, root, program, "wave-refused", "Reference engine requires logical wave64", "");
                return;
            }

            if (program.Threads is not [var x, var y, var z] || x == 0 || y == 0 || z == 0 ||
                x > MaximumThreads || y > MaximumThreads || z > MaximumThreads ||
                (ulong)x * y * z > MaximumThreads)
            {
                WriteRow(output, shader, root, program, "geometry-refused", "Invalid or unsupported thread geometry", "");
                return;
            }

            var waves = checked((int)(((ulong)x * y * z + WaveWidth - 1) / WaveWidth));
            if (TryCompile(program, waves, false, out var strictReason))
            {
                WriteRow(output, shader, root, program, "reference-compile-only", "", "");
                return;
            }

            if (TryCompile(program, waves, true, out var finiteReason))
            {
                WriteRow(output, shader, root, program, "finite-fp32-reference-compile-only", strictReason, "");
                return;
            }

            WriteRow(output, shader, root, program, "reference-refused", strictReason, finiteReason);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                                          IOException or ArgumentException or OverflowException)
        {
            WriteRow(output, shader, root, program, "input-refused", exception.Message, "");
        }
    }

    private static bool TryCompile(NativeProgram program, int waves, bool finiteFloat32, out string reason)
    {
        try
        {
            _ = NativeBufferWorkgroupProgram.Compile(program.Code, checked((int)program.VectorRegisters),
                checked((int)program.LocalBytes), waves, allowFiniteFloat32: finiteFloat32,
                allowApproximateFloat32: false);
            reason = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                                          ArgumentException or OverflowException)
        {
            reason = exception.Message;
            return false;
        }
    }

    internal static void WriteInputRefusal(TextWriter output, string shader, string root, string reason)
    {
        WriteRow(output, shader, root, null, "input-refused", reason, "");
    }

    private static void WriteRow(TextWriter output, string shader, string root, NativeProgram? program,
        string status, string strictReason, string finiteReason)
    {
        var wave = program is null ? "" : program.Wave64 ? "64" : "32";
        var threads = program?.Threads is [var x, var y, var z] ? $"{x}x{y}x{z}" : "";
        output.WriteLine($"{shader}\t{root}\t{status}\t{wave}\t{threads}\t{program?.VectorRegisters}\t" +
                         $"{program?.ScalarRegisters}\t{program?.LocalBytes}\t{program?.Code.Length}\t" +
                         $"{Clean(strictReason)}\t{Clean(finiteReason)}");
    }

    private static string Clean(string value)
    {
        return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    }
}
