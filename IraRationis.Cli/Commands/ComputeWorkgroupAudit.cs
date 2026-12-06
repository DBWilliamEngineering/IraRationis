// /*
//  * @file ComputeWorkgroupAudit.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ComputeWorkgroupAudit.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * Offline DGTE reference admission audit. Does not admit production dispatch.
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using IraRationis.Shaders.Compute.Workgroups;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Cli.Commands;

internal static class ComputeWorkgroupAudit
{
    private const int MaximumThreads = 1024;

    private const int WaveWidth = NativeBufferWorkgroupProgram.LanesPerWave;

    internal static void WriteHeader(
        TextWriter output)
    {
        output.WriteLine(
            value:
            "shader\troot\tstatus\twave\tthreads\tvgpr\tsgpr\tlocalBytes\tcodeBytes\tstrictReason\tfiniteReason");
    }

    internal static void Write(
        TextWriter output,
        string shader,
        string root,
        byte[] container)
    {
        NativeProgram? program = null;

        try
        {
            var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));

            if (programs is not [var candidate] || candidate.Stage != NativeShaderStage.Compute)
            {
                WriteRow(
                    output: output,
                    shader: shader,
                    root: root,
                    program: null,
                    status: "stage-refused",
                    strictReason: "Expected one native compute program",
                    finiteReason: string.Empty);

                return;
            }

            program = candidate;

            if (!program.Wave64)
            {
                WriteRow(
                    output: output,
                    shader: shader,
                    root: root,
                    program: program,
                    status: "wave-refused",
                    strictReason: "Reference engine requires logical wave64",
                    finiteReason: string.Empty);

                return;
            }

            if (program.Threads is not [var x, var y, var z]
                || x == 0
                || y == 0
                || z == 0
                || x > MaximumThreads
                || y > MaximumThreads
                || z > MaximumThreads
                || (ulong)x * y * z > MaximumThreads)
            {
                WriteRow(
                    output: output,
                    shader: shader,
                    root: root,
                    program: program,
                    status: "geometry-refused",
                    strictReason: "Invalid or unsupported thread geometry",
                    finiteReason: string.Empty);

                return;
            }

            var waves = checked((int)(((ulong)x * y * z + WaveWidth - 1) / WaveWidth));

            if (TryCompile(
                    program: program,
                    waves: waves,
                    finiteFloat32: false,
                    reason: out var strictReason))
            {
                WriteRow(
                    output: output,
                    shader: shader,
                    root: root,
                    program: program,
                    status: "reference-compile-only",
                    strictReason: string.Empty,
                    finiteReason: string.Empty);

                return;
            }

            if (TryCompile(
                    program: program,
                    waves: waves,
                    finiteFloat32: true,
                    reason: out var finiteReason))
            {
                WriteRow(
                    output: output,
                    shader: shader,
                    root: root,
                    program: program,
                    status: "finite-fp32-reference-compile-only",
                    strictReason: strictReason,
                    finiteReason: string.Empty);

                return;
            }

            WriteRow(
                output: output,
                shader: shader,
                root: root,
                program: program,
                status: "reference-refused",
                strictReason: strictReason,
                finiteReason: finiteReason);
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or NotSupportedException
                                              or IOException
                                              or ArgumentException
                                              or OverflowException)
        {
            WriteRow(
                output: output,
                shader: shader,
                root: root,
                program: program,
                status: "input-refused",
                strictReason: exception.Message,
                finiteReason: string.Empty);
        }
    }

    private static bool TryCompile(
        NativeProgram program,
        int waves,
        bool finiteFloat32,
        out string reason)
    {
        try
        {
            _ = NativeBufferWorkgroupProgram.Compile(
                code: program.Code,
                vectorRegisters: checked((int)program.VectorRegisters),
                localBytes: checked((int)program.LocalBytes),
                waveCount: waves,
                allowFiniteFloat32: finiteFloat32,
                allowApproximateFloat32: false);

            reason = string.Empty;

            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or NotSupportedException
                                              or ArgumentException
                                              or OverflowException)
        {
            reason = exception.Message;

            return false;
        }
    }

    internal static void WriteInputRefusal(
        TextWriter output,
        string shader,
        string root,
        string reason)
    {
        WriteRow(
            output: output,
            shader: shader,
            root: root,
            program: null,
            status: "input-refused",
            strictReason: reason,
            finiteReason: string.Empty);
    }

    private static void WriteRow(
        TextWriter output,
        string shader,
        string root,
        NativeProgram? program,
        string status,
        string strictReason,
        string finiteReason)
    {
        var wave = program is null
            ? string.Empty
            : program.Wave64
                ? "64"
                : "32";

        var threads = program?.Threads is [var x, var y, var z]
            ? $"{x}x{y}x{z}"
            : string.Empty;

        output.WriteLine(
            value: $"{shader}\t{root}\t{status}\t{wave}\t{threads}\t{program?.VectorRegisters}\t"
            + $"{program?.ScalarRegisters}\t{program?.LocalBytes}\t{program?.Code.Length}\t"
            + $"{Clean(value: strictReason)}\t{Clean(value: finiteReason)}");
    }

    private static string Clean(
        string value)
    {
        return value
            .Replace(
                oldChar: '\t',
                newChar: ' ')
            .Replace(
                oldChar: '\r',
                newChar: ' ')
            .Replace(
                oldChar: '\n',
                newChar: ' ');
    }
}
