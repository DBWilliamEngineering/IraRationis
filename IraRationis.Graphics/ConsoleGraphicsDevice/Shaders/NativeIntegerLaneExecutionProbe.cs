using IraRationis.Shaders.Native.Lowering;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Run the same instruction fixtures through each compiler, with no fallback that
    // can disguise a compiler or device failure. The authored ABI is not a guest ABI.
    private static void VerifyNativeIntegerLaneGpu(nint queue)
    {
        VerifyLaneProfile(queue, null);
        var compiler = Environment.GetEnvironmentVariable("IRX_TRUSTED_DXC_PATH");
        if (!string.IsNullOrWhiteSpace(compiler))
        {
            VerifyLaneProfile(queue, compiler);
        }
        else
        {
            Console.WriteLine("[graphics-probe] Native integer lane DXIL test not run: no trusted DXC configured.");
        }
    }

    private static void VerifyLaneProfile(nint queue, string? compiler)
    {
        const uint poison = 0xcdcdcdcdu;
        var profile = compiler is null ? "cs_5_1" : "cs_6_5";
        VerifyLaneFixture(queue, compiler, profile, "loop", NativeIntegerLaneContracts.LoopSource(),
            [3u, 10u, 20u], [1u, 0u, 13u, 33u, 0u]);
        VerifyLaneFixture(queue, compiler, profile, "loop-exact-budget", NativeIntegerLaneContracts.LoopSource(14),
            [3u, 10u, 20u], [1u, 0u, 13u, 33u, 0u]);
        VerifyLaneFixture(queue, compiler, profile, "loop-short-budget", NativeIntegerLaneContracts.LoopSource(13),
            [3u, 10u, 20u], [0u, poison, poison, poison, poison]);
        VerifyLaneFixture(queue, compiler, profile, "diamond", NativeIntegerLaneContracts.DiamondSource(),
            [0u, 12u], [1u, 9u, 21u, 1u], [1u, 12u], [1u, 7u, 19u, 0u]);
        VerifyLaneFixture(queue, compiler, profile, "carry", NativeIntegerLaneContracts.OverflowSource(),
            [uint.MaxValue, 8u, 20u], [1u, 0u, 9u, 29u, 0u]);
        VerifyLaneFixture(queue, compiler, profile, "straight-line-short-budget", NativeIntegerLaneContracts.OverflowSource(3),
            [uint.MaxValue, 8u, 20u], [0u, poison, poison, poison, poison]);
        VerifyLaneFixture(queue, compiler, profile, "loop-entry-budget", NativeIntegerLaneContracts.LoopSource(1),
            [3u, 10u, 20u], [0u, poison, poison, poison, poison]);
        VerifyLaneFixture(queue, compiler, profile, "shared-successor", NativeIntegerLaneContracts.SameSuccessorSource(),
            [0u], [1u, 0u, 1u], [7u], [1u, 7u, 0u]);
        VerifyLaneFixture(queue, compiler, profile, "entry-scc", NativeIntegerLaneContracts.EntryConditionSource(),
            [0u], [1u, 0u], [1u], [1u, 1u], [2u], [0u, poison]);
        Console.WriteLine($"[graphics-probe] Native integer lane {profile}: loop, join, carry, SCC and budget readback verified; dispatches=13 (authored ABI only).");
    }

    // The translator owns the source; this is not a path for arbitrary guest or cached
    // foreign HLSL. The trusted DXC toolchain and artifact validation remain centralized.
    private static byte[] CompileTranslatedProbeDxil(string compiler, string source, string profile)
    {
        var temporary = Directory.CreateTempSubdirectory("irx-stage-probe-");
        try
        {
            var hlsl = Path.Combine(temporary.FullName, "stage.hlsl");
            var output = Path.Combine(temporary.FullName, "stage.dxil");
            File.WriteAllText(hlsl, source);
            var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IraRationis", "cache", "lane-probe-v1");
            if (TrustedDxcCompiler.Compile(compiler, hlsl, profile, cache, output) != 0)
            {
                throw new InvalidOperationException($"Native stage DXIL compilation failed: {profile}.");
            }
            return File.ReadAllBytes(output);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static byte[] CompileTranslatedProbe(string? compiler, string source, string profile, string fixture)
    {
        Console.WriteLine($"[graphics-probe] Native lane compile: fixture={fixture}; profile={profile}; chars={source.Length}.");
        try
        {
            return compiler is null
                ? CompileHostShader(source: source, profile: profile, report: Console.Error)
                    ?? throw new InvalidOperationException($"Native lane DXBC compilation refused: {profile}.")
                : CompileTranslatedProbeDxil(compiler, source, profile);
        }
        catch (Exception exception)
        {
            // Source is authored test HLSL, not a title asset. Preserve exact line
            // numbering even if FXC reports only an internal compiler failure.
            ReportTranslatedProbeSource(fixture, profile, source, exception);
            throw;
        }
    }

    private static void ReportTranslatedProbeSource(string fixture, string profile, string source, Exception exception)
    {
        Console.Error.WriteLine($"[graphics-probe] Native lane compile failed: fixture={fixture}; profile={profile}; {exception.Message}");
        const int maximumLines = 4096;
        using var reader = new StringReader(source);
        for (var index = 1; index <= maximumLines; index++)
        {
            var line = reader.ReadLine();
            if (line is null)
            {
                return;
            }
            Console.Error.WriteLine($"[lane-hlsl] {index:D4}: {line}");
        }
        if (reader.Peek() >= 0)
        {
            Console.Error.WriteLine($"[lane-hlsl] truncated after {maximumLines} lines.");
        }
    }

    private static void VerifyLaneFixture(nint queue, string? compiler, string profile, string fixture,
        string source, params uint[][] cases)
    {
        if (cases.Length == 0 || (cases.Length & 1) != 0)
        {
            throw new ArgumentException("Lane fixture requires input/expected pairs.", nameof(cases));
        }
        nint root = 0;
        nint pipeline = 0;
        try
        {
            var bytecode = CompileTranslatedProbe(compiler, source, profile, fixture);
            CreateDescriptorComputePipeline(root: out root, pipeline: out pipeline, compiledBytecode: bytecode);
            // Reuse the same PSO for different branch decisions and invocation inputs.
            for (var index = 0; index < cases.Length; index += 2)
            {
                Console.WriteLine($"[graphics-probe] Native lane dispatch: fixture={fixture}; profile={profile}; case={index / 2}.");
                VerifyLogicalVccDispatch(queue: queue, root: root, pipeline: pipeline,
                    input: cases[index], expected: cases[index + 1]);
            }
        }
        finally
        {
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: root);
        }
    }
}
