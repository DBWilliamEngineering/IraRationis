using System.Numerics;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Media;
using IraRationis.Shaders.Native.Lowering;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Exercises the same native PSO creation, command submission, barriers and pixel readback
    // as the existing programmable renderer. Inputs are authored, not inferred from guest memory.
    private static void VerifyNativeRasterLaneGpu()
    {
        var vertexSource = NativeRasterLaneContracts.VertexSource();
        var pixelSource = NativeRasterLaneContracts.PixelSource();
        var vertex = CompileTranslatedProbe(null, vertexSource, "vs_5_1", "raster-vertex");
        var pixel = CompileTranslatedProbe(null, pixelSource, "ps_5_1", "raster-pixel");
        using var context = new MediaGpuContext(report: Console.Out, useRuntimeDevice: true);
        VerifyTranslatedRasterPair(context, vertex, pixel, "5.1 DXBC");

        var compiler = Environment.GetEnvironmentVariable("IRX_TRUSTED_DXC_PATH");
        if (string.IsNullOrWhiteSpace(compiler))
        {
            Console.WriteLine("[graphics-probe] Native raster lane DXIL test not run: no trusted DXC configured.");
            return;
        }
        vertex = CompileTranslatedProbe(compiler, vertexSource, "vs_6_5", "raster-vertex");
        pixel = CompileTranslatedProbe(compiler, pixelSource, "ps_6_5", "raster-pixel");
        VerifyTranslatedRasterPair(context, vertex, pixel, "6.5 DXIL");
    }

    private static void VerifyTranslatedRasterPair(MediaGpuContext context, byte[] vertex, byte[] pixel, string profile)
    {
        using var renderer = new ProgrammableRasterPipeline(context, vertex, pixel);
        var positions = new Vector4[]
        {
            new(-1, -1, 0, 1), new(-1, 3, 0, 1), new(3, -1, 0, 1)
        };
        // Vertex native instructions halve RGB; pixel native instructions add 0.5 to red
        // and double green. Expected results are independently specified, not evaluated
        // through the compiler under test. Export snapshots must survive later VGPR writes.
        VerifyTranslatedRasterDraw(renderer, positions, new Vector4(0.5f, 0.25f, 0.75f, 1), [191, 64, 96, 255]);
        VerifyTranslatedRasterDraw(renderer, positions, new Vector4(0.25f, 0.75f, 0.5f, 1), [159, 191, 64, 255]);
        Console.WriteLine($"[graphics-probe] Native raster lane {profile}: draws=2; pixels=128; FP32 arithmetic, export snapshots and PSO reuse readback verified (authored ABI only).");
    }

    private static void VerifyTranslatedRasterDraw(ProgrammableRasterPipeline renderer, Vector4[] positions,
        Vector4 color, ReadOnlySpan<byte> expected)
    {
        var vertices = new RasterVertex[positions.Length];
        for (var index = 0; index < vertices.Length; index++)
        {
            vertices[index] = new RasterVertex(position: positions[index], color: color, texCoord: Vector4.Zero);
        }
        var actual = renderer.Render(vertices: vertices, rgba: [255, 255, 255, 255],
            textureWidth: 1, textureHeight: 1, width: 8, height: 8);
        if (actual.Length != 8 * 8 * 4)
        {
            throw new InvalidOperationException("Translated raster readback extent differs.");
        }
        for (var offset = 0; offset < actual.Length; offset += 4)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                // UNORM conversion and interpolation can differ by a single code value.
                if (Math.Abs(actual[offset + channel] - expected[channel]) > (channel == 3 ? 0 : 1))
                {
                    throw new InvalidOperationException($"Translated raster pixel {offset / 4}, channel {channel}: expected {expected[channel]}, actual {actual[offset + channel]}.");
                }
            }
        }
    }
}
