// /*
//  * @file ShaderInspection.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ShaderInspection.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static readonly bool InspectNativeShaders =
        Environment.GetEnvironmentVariable(variable: "IRX_TRACE_SHADER_DECODE") == "1";

    private static void InspectBoundPipeline(
        nint pipeline)
    {
        if (!InspectNativeShaders || pipeline == 0)
        {
            return;
        }

        // Snapshot shared containers under the registry lock, then decompress outside it.
        List<(string Hash, ComputeShaderContainer Container)> shaders = new();

        lock (PipelineGate)
        {
            if (ComputePipelines.TryGetValue(
                    key: pipeline,
                    value: out var compute))
            {
                shaders.Add(item: (compute.Hash, compute.Shader));
            }

            if (GraphicsPipelines.TryGetValue(
                    key: pipeline,
                    value: out var graphics))
            {
                foreach (var shader in graphics.Shaders)
                {
                    shaders.Add(item: (shader.Hash, shader.Container));
                }
            }
        }

        foreach ((var hash, var container) in shaders)
        {
            if (Interlocked.Exchange(
                    location1: ref container.Inspected,
                    value: 1)
                != 0)
            {
                continue;
            }

            try
            {
                var native = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container.Bytes));

                Console.Error.WriteLine(
                    value: $"[shader] {hash[..16]} native programs={native.Count} (diagnostic, not executable).");

                foreach (var program in native)
                {
                    try
                    {
                        var ir = Rdna2ScalarCompiler.Decode(code: program.Code);

                        Console.Error.WriteLine(
                            value:
                            $"[shader] {program.Stage} wave{(program.Wave64 ? 64 : 32)} scalar IR instructions={ir.Count}.");
                    }
                    catch (NotSupportedException ex)
                    {
                        Console.Error.WriteLine(value: $"[shader] {program.Stage}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException
                                           or IOException
                                           or ArgumentException
                                           or NotSupportedException)
            {
                Console.Error.WriteLine(value: $"[shader] {hash[..16]} native inspection refused: {ex.Message}");
            }
        }
    }
}
