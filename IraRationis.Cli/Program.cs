// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file        Program.cs
 * @description Routes IRX commands and reports startup or diagnostic failures.
 * @author      Damon William
 * @date        2026-11-27
 */
// SPDX-License-Identifier: GPL-3.0-or-later

using System.ComponentModel;
using IraRationis.Cli.Commands;
using IraRationis.Cli.Diagnostics.Instructions;
using IraRationis.Cli.Diagnostics.Memory;
using IraRationis.Cli.Diagnostics.Network;
using IraRationis.Cli.Interop;
using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.Graphics.Device;
using IraRationis.Graphics.Diagnostics;
using IraRationis.Graphics.Presentation;
using IraRationis.HLE.Memory;
using IraRationis.Loader.Imports.Models;
using IraRationis.Loader.Instructions;

namespace IraRationis.Cli;

internal static class Program
{
    private static int Main(
        string[] args)
    {
        if (args is ["--help" or "-h"])
        {
            PrintUsage(writer: Console.Out);

            return 0;
        }

        try
        {
            if (args is ["shader-corpus-input-test"])
            {
                return ShaderCorpusInputContracts.Execute(report: Console.Out);
            }

            if (args is ["shader-cache-test"])
            {
                return ConsoleGraphicsDevice.VerifyShaderWorkbenchContracts();
            }

            if (args.Length > 0 && args[0] == "shader-dxc")
            {
                return args.Length == 6
                    ? ConsoleGraphicsDevice.CompileTrustedDxc(
                        compiler: args[1],
                        source: args[2],
                        profile: args[3],
                        cache: args[4],
                        output: args[5])
                    : 2;
            }

            if (args is ["shader-store-precompile", var storeInventory, var storeCache, var storeReport])
            {
                return ConsoleGraphicsDevice.PrepareNativeStoreKernels(
                    inventory: storeInventory,
                    cache: storeCache,
                    reportPath: storeReport,
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "shader-precompile")
            {
                return ShaderPrecompileCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "pipeline-corpus-merge")
            {
                return PipelineCorpusMergeCommand.Execute(args: args[1..], output: Console.Out);
            }

            if (args is ["pipeline-corpus-merge-test"])
            {
                return PipelineCorpusMergeContracts.Verify(output: Console.Out);
            }


            if (args.Length is 1 or 2 && args[0] == "pipeline-warm")
            {
                Environment.SetEnvironmentVariable(
                    variable: "IRX_NATIVE_PSO_CACHE",
                    value: "1");

                return ConsoleGraphicsDevice.WarmAllNativePipelines(
                    output: Console.Out,
                    requiredManifest: args.Length == 2
                        ? Path.GetFullPath(path: args[1])
                        : null);
            }

            if (args is ["pipeline-warm-diagnostics"])
            {
                Environment.SetEnvironmentVariable(
                    variable: "IRX_NATIVE_PSO_CACHE",
                    value: "1");

                return ConsoleGraphicsDevice.WarmAllNativePipelines(
                    output: Console.Out,
                    diagnostics: true);
            }

            if (args is ["pipeline-inventory"])
            {
                return ConsoleGraphicsDevice.WriteNativePipelineInventory(output: Console.Out);
            }

            if (args.Length >= 3 && args[0] == "guest-pipeline-link")
            {
                var materializeStores = false;
                var materializeRaster = false;
                foreach (var option in args.AsSpan(3))
                {
                    if (option == "--native-stores" && !materializeStores)
                    {
                        materializeStores = true;
                    }
                    else if (option == "--native-raster" && !materializeRaster)
                    {
                        materializeRaster = true;
                    }
                    else
                    {
                        throw new ArgumentException($"Unknown or duplicate guest pipeline option: {option}.");
                    }
                }
                return GuestPipelineLinkCommand.Execute(args[1], args[2], Console.Out,
                    materializeStores, materializeRaster);
            }

            if (args.Length > 0 && args[0] == "shader-warm")
            {
                return ShaderWarmCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "shader-bindings")
            {
                return ShaderBindingsCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "shader-replay")
            {
                return ShaderReplayCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "shader-lower")
            {
                return ShaderLowerCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "shader-corpus")
            {
                return ShaderCorpusCommand.Execute(
                    args: args[1..],
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "network-trace")
            {
                return NetworkTraceCommand.Execute(
                    args: args[1..],
                    report: Console.Out);
            }

            if (args is ["instruction-profile", var titleLog, var reportDirectory])
            {
                return InstructionProfileCommand.Execute(
                    titleLog: titleLog,
                    reportDirectory: reportDirectory,
                    output: Console.Out);
            }

            if (args.Length > 0 && args[0] == "media-probe")
            {
                return MediaProbeCommand.Execute(
                    args: args[1..],
                    writer: Console.Out);
            }

            if (args is ["graphics-probe"])
            {
                ConsoleGraphicsDevice.ConfigureSampledTextureAuthority(
                    reserve: PhysicalPageModule.ReserveTextureGpuBacking,
                    retire: PhysicalPageModule.RetireTextureGpuBacking,
                    capture: PhysicalPageModule.CaptureSampledTextureBacking);

                return DeviceProbe.Execute(writer: Console.Out);
            }

            if (args.Length > 0 && args[0] == "pipeline-resolve")
            {
                if (args is [var _, var archive, var capture])
                {
                    return PipelineResolveCommand.Execute(
                        archivePath: archive,
                        captureDirectory: capture,
                        writer: Console.Out);
                }

                PrintUsage(writer: Console.Error);

                return 2;
            }

            switch (args.Length)
            {
                case > 0 when args[0] == "present-probe":

                    return PresentationProbe.Execute(
                        args: args[1..],
                        writer: Console.Out);

                case > 0 when args[0] == "memory-probe":

                    return MemoryProbe.Execute(
                        args: args[1..],
                        writer: Console.Out);
            }

            if (args is ["veh-probe"])
            {
                ConsoleInstructionHandler.VerifyManagedExceptionDispatch();

                Console.WriteLine(value: "Native VEH managed exception probe passed.");

                return 0;
            }

            if (args is ["instruction-probe"])
            {
                InstructionMemoryProbe.Run(output: Console.Out);

                return 0;
            }

            if (args.Length == 0
                || args[0] == "run"
                || (args.Length == 1
                    && Path
                        .GetExtension(path: args[0])
                        .Equals(
                            value: ".exe",
                            comparisonType: StringComparison.OrdinalIgnoreCase)))
            {
                return Run(args: args);
            }

            if (args.Length > 2
                || args[0] is not ("inspect" or "shader" or "archive")
                || (args[0] != "inspect" && args.Length != 2))
            {
                PrintUsage(writer: Console.Error);

                return 2;
            }

            var path = args.Length == 2
                ? args[1]
                : ExecutablePicker.Select();

            if (path is null)
            {
                return 0;
            }

            var data = File.ReadAllBytes(path: path);

            switch (args[0])
            {
                case "inspect":

                    InspectCommand.Execute(
                        data: data,
                        writer: Console.Out);

                    break;

                case "shader":

                    ShaderCommand.Execute(
                        data: data,
                        writer: Console.Out);

                    break;

                case "archive":

                    ArchiveCommand.Execute(
                        data: data,
                        output: Console.Out);

                    break;
            }

            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or OverflowException
                                              or InvalidOperationException
                                              or PlatformNotSupportedException
                                              or Win32Exception
                                              or DllNotFoundException
                                              or EntryPointNotFoundException
                                              or BadImageFormatException
                                              or TimeoutException)
        {
            Console.Error.WriteLine(value: exception.Message);

            return 1;
        }
    }

    private static int Run(
        string[] args)
    {
        string? path = null;
        var bindOnly = false;
        var strict = false;
        var console = ConsoleModel.SeriesX;
        var policy = UnimplementedPolicy.Trap;

        var start = args.Length > 0 && args[0] == "run"
            ? 1
            : 0;

        for (var index = start; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--bind-only":

                    bindOnly = true;

                    break;

                case "--strict":

                    strict = true;

                    break;

                case "--execute":

                    break;

                case "--console" when index + 1 < args.Length:

                    console = args[++index] switch
                    {
                        "series-x" => ConsoleModel.SeriesX,
                        "series-s" => ConsoleModel.SeriesS,
                        var _ => throw new ArgumentException(message: "Expected series-x or series-s.")
                    };

                    break;

                case "--unimplemented" when index + 1 < args.Length:

                    policy = args[++index] switch
                    {
                        "trap" => UnimplementedPolicy.Trap,
                        "zero" => UnimplementedPolicy.ReturnZero,
                        var _ => throw new ArgumentException(message: "Expected trap or zero.")
                    };

                    break;

                default:

                    if (path is not null
                        || args[index]
                            .StartsWith(value: '-'))
                    {
                        throw new ArgumentException(message: $"Unknown argument: {args[index]}");
                    }

                    path = args[index];

                    break;
            }
        }

        path ??= ExecutablePicker.Select();

        return path is null
            ? 0
            : RunCommand.Execute(
                executable: path,
                bindOnly: bindOnly,
                strict: strict,
                console: console,
                policy: policy);
    }

    private static void PrintUsage(
        TextWriter writer)
    {
        writer.WriteLine(value: "Ira Rationis | Abaddon | 0.2.0-preview.1");

        writer.WriteLine(
            value:
            "Usage: irx [file] | irx run [file] [--bind-only] [--strict] [--console series-x|series-s] [--unimplemented trap|zero]");

        writer.WriteLine(value: "       irx veh-probe");

        writer.WriteLine(value: "       irx instruction-probe");

        writer.WriteLine(
            value: "       irx network-trace <pid> <output.etl> [seconds:1..300] (elevated diagnostic terminal)");

        writer.WriteLine(value: "       irx graphics-probe");

        writer.WriteLine(value: "       irx present-probe [--seconds 1..120] [--fps 1..240] [--gpu-upload]");

        writer.WriteLine(value: "       irx memory-probe [--mib 1..256] [--iterations 1..100] [--adapter N]");

        writer.WriteLine(value: "       irx memory-probe --self-test");

        writer.WriteLine(
            value: "       irx media-probe <ffmpeg.exe> <local clip> [--play|--stream|--gpu|--stream-gpu]");

        writer.WriteLine(value: "       irx media-probe --mf <local MP4> [--play|--gpu]");

        writer.WriteLine(value: "       irx inspect [file] | irx shader <file> | irx archive <file>");

        writer.WriteLine(value: "       irx pipeline-resolve <shader-archive> <capture-directory>");
        writer.WriteLine(value: "       irx shader-corpus <archive-or-directory> <report-directory> [workers:1..16]");
        writer.WriteLine(value: "       irx shader-lower <cdxil> <output.hlsl> [program-index]");
        writer.WriteLine(value: "       irx shader-cache-test");
        writer.WriteLine(value: "       irx instruction-profile <title-log> <report-directory>");
        writer.WriteLine(value: "       irx shader-dxc <dxc.exe> <trusted.hlsl> <profile> <cache-root> <output.dxil>");
        writer.WriteLine(value: "       irx shader-precompile <archive-or-directory> <cache-root> <report.tsv> [additional-input ...]");
        writer.WriteLine(value: "       irx shader-store-precompile <capture-directory> <cache-root> <new-report.tsv>");
        writer.WriteLine(value: "       irx shader-warm <cache-directory> [trusted-host-request-directory]");
        writer.WriteLine(value: "       irx pipeline-warm [required-host-pipelines.tsv]");
        writer.WriteLine(value: "       irx pipeline-warm-diagnostics | irx pipeline-inventory");
        writer.WriteLine(value: "       irx guest-pipeline-link <inventory-directory> <shader-precompile.tsv> [--native-stores] [--native-raster]");
        writer.WriteLine(value: "       irx pipeline-corpus-merge <new-directory> <capture-directory> [...]");
        writer.WriteLine(value: "       irx pipeline-corpus-merge-test");
        writer.WriteLine(value: "       irx shader-replay <shaders.rpf> <programs.tsv> <report.tsv>");

        writer.WriteLine(
            value: "       irx shader-bindings [--compute-routes] <pipeline-inventory-directory> <report-directory>");

        writer.WriteLine(
            value:
            "Omit the run path to open the Windows executable picker. Run only trusted title files; this is not a sandbox.");
    }
}
