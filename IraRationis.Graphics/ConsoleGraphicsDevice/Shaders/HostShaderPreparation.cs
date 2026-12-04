// SPDX-License-Identifier: GPL-3.0-or-later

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
    private static readonly HashSet<string> CapturedHostShaderRequests = new(StringComparer.Ordinal);
    private static readonly UTF8Encoding StrictShaderUtf8 = new(false, true);

    // Only authored host HLSL passed by the existing production compiler. Never a guest binary.
    private static void CaptureHostShaderRequest(string source, string profile, TextWriter report)
    {
        var directory = Environment.GetEnvironmentVariable("IRX_HOST_SHADER_REQUEST_DIR");

        if (string.IsNullOrWhiteSpace(directory) || !IsWarmProfile(profile) ||
            source.Length > MaximumWarmSourceBytes || StrictShaderUtf8.GetByteCount(source) > MaximumWarmSourceBytes)
        {
            return;
        }

        var name = WarmRequestName(source, profile);

        lock (ShaderRequestGate)
        {
            if (CapturedHostShaderRequests.Count >= MaximumCapturedRequests || !CapturedHostShaderRequests.Add(name))
            {
                return;
            }

            string? temporary = null;

            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, name);

                if (!File.Exists(path))
                {
                    temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                    File.WriteAllText(temporary, source, StrictShaderUtf8);

                    try
                    {
                        File.Move(temporary, path);
                    }
                    catch (IOException) when (File.Exists(path))
                    {
                        // Another process already recorded the same content-addressed request.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                CapturedHostShaderRequests.Remove(name);
                report.WriteLine($"[shader-warm] request capture failed: {ex.Message}");
            }
            finally
            {
                if (temporary is not null)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Best effort only; never stop a title for optional cache evidence.
                    }
                }
            }
        }
    }

    public static int WarmHostShaders(string? requestDirectory, TextWriter report)
    {
        var requests = new Dictionary<string, (string Profile, string Source)>(StringComparer.Ordinal);

        void Add(string profile, string source)
        {
            requests.TryAdd(WarmRequestName(source, profile), (profile, source));

            if (requests.Count > MaximumWarmRequests)
            {
                throw new InvalidDataException("Host shader warm request budget exceeded.");
            }
        }

        // Use exactly the sources and profiles consumed by the existing production paths.
        Add("vs_5_1", EntityMaskClearDepthCompiler.VertexSource);
        Add("ps_5_1", EntityMaskClearDepthCompiler.PixelSource);
        Add("vs_5_1", DepthDownsampleCompiler.VertexHostSource);
        Add("ps_5_1", DepthDownsampleCompiler.HostSource);
        Add("vs_5_1", DecorationAtlasCompiler.VertexSource);
        Add("ps_5_1", DecorationAtlasCompiler.PixelSource);
        Add("ps_5_1", DecorationBlendCompiler.PixelSource);
        Add("ps_5_1", DecorationNormalCompiler.PixelSource);

        Add("vs_5_1", LightingLookupCompiler.VertexSource);

        foreach (var program in LightingLookupCompiler.PixelPrograms)
        {
            Add("ps_5_1", program.PixelSource);
        }


        for (var mask = DecorationMaterialFamily.PrimaryOutput;
             mask <= DecorationMaterialFamily.MaximumOutputMask;
             mask += 2)
        {
            Add("ps_5_1", DecorationPackedChannelsCompiler.CreatePixelSource(mask));
        }

        if (Environment.GetEnvironmentVariable("IRX_EXPERIMENTAL_BLOCK_ENCODER") == "1")
        {
            Add("cs_5_1", CapturedBlockEncoderCompiler.HostSource);
        }

        Add("vs_5_1", IndexedUiCompiler.VertexSource);
        Add("ps_5_1", IndexedUiCompiler.PixelSource);
        Add("ps_5_1", IndexedUiCompiler.PlainPixelSource);
        Add("vs_5_1", IndexedUiCompiler.AlphaVertexSource);
        Add("ps_5_1", IndexedUiCompiler.AlphaPixelSource);
        Add("vs_5_1", IndexedUiCompiler.DualAlphaVertexSource);
        Add("ps_5_1", IndexedUiCompiler.DualAlphaPixelSource);
        Add("vs_5_1", IndexedUiCompiler.BatchedMaskVertexSource);
        Add("ps_5_1", IndexedUiCompiler.BatchedMaskPixelSource);
        Add("vs_5_1", IndexedUiCompiler.BatchedDualTextureVertexSource);
        Add("ps_5_1", IndexedUiCompiler.BatchedDualTexturePixelSource);
        Add("vs_5_1", IndexedUiCompiler.TransformedTextureVertexSource);
        Add("ps_5_1", IndexedUiCompiler.TransformedTexturePixelSource);
        Add("cs_5_1", Rdna2ColorLutCompiler.GetHostSource());
        Add("cs_5_1", StencilMaskedDilationCompiler.HostSource);
        Add("cs_5_1", WaveMipReductionCompiler.GetHostSource(3));
        Add("cs_5_1", WaveMipReductionCompiler.GetHostSource(4));

        for (uint format = 1; format < 128; format++)
        {
            if (CurveLutCompiler.SupportsFormat(format))
            {
                Add("cs_5_1", CurveLutCompiler.CreateHostSource(format));
                Add("cs_5_1", CurveLutCompiler.CreateHostSource(format, 3));
            }
        }

        // Local trusted source requests only. A matching hash guards against accidental corruption,
        // not malicious source. Never load this directory from a title archive or the internet.
        if (!string.IsNullOrWhiteSpace(requestDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(requestDirectory, "*.hlsl").Take(MaximumWarmRequests + 1))
            {
                var info = new FileInfo(path);
                var name = info.Name;

                if (name.Length != 76 || name[6] != '-' || !IsWarmProfile(name[..6]) ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaximumWarmSourceBytes)
                {
                    throw new InvalidDataException($"Invalid warm request: {name}");
                }

                var source = File.ReadAllText(path, StrictShaderUtf8);
                var profile = name[..6];

                if (!string.Equals(name, WarmRequestName(source, profile), StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"Warm request digest mismatch: {name}");
                }

                Add(profile, source);
            }
        }

        EnsureShaderWorkbench();
        report = TextWriter.Synchronized(report);
        var prepared = 0;
        var processed = 0;
        ShaderWork.BatchProgress("Host warm", 0, requests.Count, 0);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, args) =>
        {
            args.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        report.WriteLine(
            $"[shader-warm] known host variants={requests.Count}; archive-wide native translation is not implemented. Cache hits count as prepared, not new compilations.");

        try
        {
            Parallel.ForEach(requests.OrderBy(static pair => pair.Key, StringComparer.Ordinal),
                new ParallelOptions
                    { MaxDegreeOfParallelism = ShaderCompilerWorkers, CancellationToken = cancellation.Token }, pair =>
                {
                    var (name, request) = pair;
                    // Require a valid persistent artifact, not just a successful in-memory compilation.
                    var bytecode = CompilePersistentShader(request.Source, request.Profile, report, true);

                    if (bytecode is not null)
                    {
                        Interlocked.Increment(ref prepared);
                        report.WriteLine($"[shader-warm] ready {name} bytes={bytecode.Length}");
                    }
                    else
                    {
                        report.WriteLine($"[shader-warm] refused {name}");
                    }

                    ShaderWork.BatchProgress("Host warm", Interlocked.Increment(ref processed), requests.Count,
                        Volatile.Read(ref prepared));
                });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            report.WriteLine("[shader-warm] cancelled; completed artifacts are resumable.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }

        report.WriteLine($"[shader-warm] prepared={prepared}/{requests.Count}; host bytecode only, PSOs not warmed.");

        return prepared == requests.Count ? 0 : 1;
    }

    private static bool IsWarmProfile(string profile)
    {
        return profile is "vs_5_1" or "ps_5_1" or "gs_5_1" or "cs_5_1" or "hs_5_1" or "ds_5_1";
    }

    private static string WarmRequestName(string source, string profile)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.ASCII.GetBytes(profile + "\0"));
        hash.AppendData(StrictShaderUtf8.GetBytes(source));

        return profile + "-" + Convert.ToHexString(hash.GetHashAndReset()) + ".hlsl";
    }
}
