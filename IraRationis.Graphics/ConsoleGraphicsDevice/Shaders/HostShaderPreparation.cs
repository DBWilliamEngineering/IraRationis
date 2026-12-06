// /*
//  * @file HostShaderPreparation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\HostShaderPreparation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.ColorLut;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumWarmRequests = 192;

    private const int MaximumCapturedRequests = 128;

    private const int MaximumWarmSourceBytes = 1024 * 1024;

    private static readonly Lock ShaderRequestGate = new();

    private static readonly HashSet<string> CapturedHostShaderRequests = new(comparer: StringComparer.Ordinal);

    private static readonly UTF8Encoding StrictShaderUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    // Only authored host HLSL passed by the existing production compiler. Never a guest binary.
    private static void CaptureHostShaderRequest(
        string source,
        string profile,
        TextWriter report)
    {
        var directory = Environment.GetEnvironmentVariable(variable: "IRX_HOST_SHADER_REQUEST_DIR");

        if (string.IsNullOrWhiteSpace(value: directory)
            || !IsWarmProfile(profile: profile)
            || source.Length > MaximumWarmSourceBytes
            || StrictShaderUtf8.GetByteCount(chars: source) > MaximumWarmSourceBytes)
        {
            return;
        }

        var name = WarmRequestName(
            source: source,
            profile: profile);

        lock (ShaderRequestGate)
        {
            if (CapturedHostShaderRequests.Count >= MaximumCapturedRequests
                || !CapturedHostShaderRequests.Add(item: name))
            {
                return;
            }

            string? temporary = null;

            try
            {
                Directory.CreateDirectory(path: directory);

                var path = Path.Combine(
                    path1: directory,
                    path2: name);

                if (!File.Exists(path: path))
                {
                    temporary = Path.Combine(
                        path1: directory,
                        path2: Guid
                            .NewGuid()
                            .ToString(format: "N")
                        + ".tmp");

                    File.WriteAllText(
                        path: temporary,
                        contents: source,
                        encoding: StrictShaderUtf8);

                    try
                    {
                        File.Move(
                            sourceFileName: temporary,
                            destFileName: path);
                    }
                    catch (IOException) when (File.Exists(path: path))
                    {
                        // Another process already recorded the same content-addressed request.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                CapturedHostShaderRequests.Remove(item: name);
                report.WriteLine(value: $"[shader-warm] request capture failed: {ex.Message}");
            }
            finally
            {
                if (temporary is not null)
                {
                    try
                    {
                        File.Delete(path: temporary);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Best effort only; never stop a title for optional cache evidence.
                    }
                }
            }
        }
    }

    public static int WarmHostShaders(
        string? requestDirectory,
        TextWriter report)
    {
        var requests = new Dictionary<string, (string Profile, string Source)>(comparer: StringComparer.Ordinal);

        void Add(
            string profile,
            string source)
        {
            requests.TryAdd(
                key: WarmRequestName(
                    source: source,
                    profile: profile),
                value: (profile, source));

            if (requests.Count > MaximumWarmRequests)
            {
                throw new InvalidDataException(message: "Host shader warm request budget exceeded.");
            }
        }

        // Use exactly the sources and profiles consumed by the existing production paths.
        Add(
            profile: "vs_5_1",
            source: EntityMaskClearDepthCompiler.VertexSource);

        Add(
            profile: "ps_5_1",
            source: EntityMaskClearDepthCompiler.PixelSource);

        Add(
            profile: "vs_5_1",
            source: DepthDownsampleCompiler.VertexHostSource);

        Add(
            profile: "ps_5_1",
            source: DepthDownsampleCompiler.HostSource);

        Add(
            profile: "vs_5_1",
            source: DecorationAtlasCompiler.VertexSource);

        Add(
            profile: "ps_5_1",
            source: DecorationAtlasCompiler.PixelSource);

        Add(
            profile: "ps_5_1",
            source: DecorationBlendCompiler.PixelSource);

        Add(
            profile: "ps_5_1",
            source: DecorationNormalCompiler.PixelSource);

        Add(
            profile: "vs_5_1",
            source: LightingLookupCompiler.VertexSource);

        foreach (var program in LightingLookupCompiler.PixelPrograms)
        {
            Add(
                profile: "ps_5_1",
                source: program.PixelSource);
        }

        for (var mask = DecorationMaterialFamily.PrimaryOutput;
             mask <= DecorationMaterialFamily.MaximumOutputMask;
             mask += 2)
        {
            Add(
                profile: "ps_5_1",
                source: DecorationPackedChannelsCompiler.CreatePixelSource(writableOutputs: mask));
        }

        if (Environment.GetEnvironmentVariable(variable: "IRX_EXPERIMENTAL_BLOCK_ENCODER") == "1")
        {
            Add(
                profile: "cs_5_1",
                source: CapturedBlockEncoderCompiler.HostSource);
        }

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.VertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.PixelSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.PlainPixelSource);

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.AlphaVertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.AlphaPixelSource);

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.DualAlphaVertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.DualAlphaPixelSource);

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.BatchedMaskVertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.BatchedMaskPixelSource);

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.BatchedDualTextureVertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.BatchedDualTexturePixelSource);

        Add(
            profile: "vs_5_1",
            source: IndexedUiCompiler.TransformedTextureVertexSource);

        Add(
            profile: "ps_5_1",
            source: IndexedUiCompiler.TransformedTexturePixelSource);

        Add(
            profile: "cs_5_1",
            source: Rdna2ColorLutCompiler.GetHostSource());

        Add(
            profile: "cs_5_1",
            source: StencilMaskedDilationCompiler.HostSource);

        Add(
            profile: "cs_5_1",
            source: WaveMipReductionCompiler.GetHostSource(levels: 3));

        Add(
            profile: "cs_5_1",
            source: WaveMipReductionCompiler.GetHostSource(levels: 4));

        for (uint format = 1; format < 128; format++)
        {
            if (CurveLutCompiler.SupportsFormat(format: format))
            {
                Add(
                    profile: "cs_5_1",
                    source: CurveLutCompiler.CreateHostSource(format: format));

                Add(
                    profile: "cs_5_1",
                    source: CurveLutCompiler.CreateHostSource(
                        format: format,
                        segments: 3));
            }
        }

        // Local trusted source requests only. A matching hash guards against accidental corruption,
        // not malicious source. Never load this directory from a title archive or the internet.
        if (!string.IsNullOrWhiteSpace(value: requestDirectory))
        {
            foreach (var path in Directory
                         .EnumerateFiles(
                             path: requestDirectory,
                             searchPattern: "*.hlsl")
                         .Take(count: MaximumWarmRequests + 1))
            {
                var info = new FileInfo(fileName: path);
                var name = info.Name;

                if (name.Length != 76
                    || name[index: 6] != '-'
                    || !IsWarmProfile(profile: name[..6])
                    || (info.Attributes & FileAttributes.ReparsePoint) != 0
                    || info.Length > MaximumWarmSourceBytes)
                {
                    throw new InvalidDataException(message: $"Invalid warm request: {name}");
                }

                var source = File.ReadAllText(
                    path: path,
                    encoding: StrictShaderUtf8);

                var profile = name[..6];

                if (!string.Equals(
                        a: name,
                        b: WarmRequestName(
                            source: source,
                            profile: profile),
                        comparisonType: StringComparison.Ordinal))
                {
                    throw new InvalidDataException(message: $"Warm request digest mismatch: {name}");
                }

                Add(
                    profile: profile,
                    source: source);
            }
        }

        EnsureShaderWorkbench();
        report = TextWriter.Synchronized(writer: report);
        var prepared = 0;
        var processed = 0;

        ShaderWork.BatchProgress(
            batch: "Host warm",
            done: 0,
            total: requests.Count,
            ready: 0);

        using var cancellation = new CancellationTokenSource();

        ConsoleCancelEventHandler handler = (_, args) =>
        {
            args.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += handler;

        report.WriteLine(
            value:
            $"[shader-warm] known host variants={requests.Count}; archive-wide native translation is not implemented. Cache hits count as prepared, not new compilations.");

        try
        {
            Parallel.ForEach(
                source: requests.OrderBy(
                    keySelector: static pair => pair.Key,
                    comparer: StringComparer.Ordinal),
                parallelOptions: new ParallelOptions
                    { MaxDegreeOfParallelism = ShaderCompilerWorkers, CancellationToken = cancellation.Token },
                body: pair =>
                {
                    (var name, var request) = pair;

                    // Require a valid persistent artifact, not just a successful in-memory compilation.
                    var bytecode = CompilePersistentShader(
                        source: request.Source,
                        profile: request.Profile,
                        report: report,
                        requirePersistence: true);

                    if (bytecode is not null)
                    {
                        Interlocked.Increment(location: ref prepared);
                        report.WriteLine(value: $"[shader-warm] ready {name} bytes={bytecode.Length}");
                    }
                    else
                    {
                        report.WriteLine(value: $"[shader-warm] refused {name}");
                    }

                    ShaderWork.BatchProgress(
                        batch: "Host warm",
                        done: Interlocked.Increment(location: ref processed),
                        total: requests.Count,
                        ready: Volatile.Read(location: ref prepared));
                });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            report.WriteLine(value: "[shader-warm] cancelled; completed artifacts are resumable.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }

        report.WriteLine(
            value: $"[shader-warm] prepared={prepared}/{requests.Count}; host bytecode only, PSOs not warmed.");

        return prepared == requests.Count
            ? 0
            : 1;
    }

    private static bool IsWarmProfile(
        string profile)
    {
        return profile is "vs_5_1" or "ps_5_1" or "gs_5_1" or "cs_5_1" or "hs_5_1" or "ds_5_1";
    }

    private static string WarmRequestName(
        string source,
        string profile)
    {
        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);
        hash.AppendData(data: Encoding.ASCII.GetBytes(s: profile + "\0"));
        hash.AppendData(data: StrictShaderUtf8.GetBytes(s: source));

        return profile + "-" + Convert.ToHexString(inArray: hash.GetHashAndReset()) + ".hlsl";
    }
}
