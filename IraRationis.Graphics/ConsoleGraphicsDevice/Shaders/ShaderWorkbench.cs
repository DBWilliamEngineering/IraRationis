// /*
//  * @file ShaderWorkbench.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ShaderWorkbench.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Security.Cryptography;
using System.Text;
using IraRationis.Graphics.Presentation;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.VertexFetch;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const long CompilerMemoryBudget = 2L << 30;

    private const int MaximumCompilerWorkers = 16;

    private static readonly Lazy<byte[]?> TranslatorFingerprint = new(valueFactory: ReadTranslatorFingerprint);

    private static readonly Lock[] ShaderCacheShardLocks = CreateShaderCacheShardLocks();

    public static int ShaderCompilerWorkers
    {
        get
        {
            return ShaderCompilerAdmission.WorkerCount;
        }
    }

    private static SemaphoreSlim ShaderCompilerSlots
    {
        get
        {
            return ShaderCompilerAdmission.Slots;
        }
    }

    private static Lock[] CreateShaderCacheShardLocks()
    {
        var locks = new Lock[256];

        for (var index = 0; index < locks.Length; index++)
        {
            locks[index] = new Lock();
        }

        return locks;
    }

    private static int ReadShaderCompilerWorkers()
    {
        var requested = Math.Clamp(
            value: Environment.ProcessorCount / 2,
            min: 1,
            max: MaximumCompilerWorkers);

        if (int.TryParse(
                s: Environment.GetEnvironmentVariable(variable: "IRX_SHADER_COMPILER_WORKERS"),
                result: out var parsed))
        {
            requested = Math.Clamp(
                value: parsed,
                min: 1,
                max: MaximumCompilerWorkers);
        }

        // Admission estimate, not a promise about native compiler allocations. Reserve 2 GiB for the host.
        var available = GC.GetGCMemoryInfo()
            .TotalAvailableMemoryBytes;

        var memoryLimit = available > CompilerMemoryBudget
            ? Math.Clamp(
                value: (available - CompilerMemoryBudget) / CompilerMemoryBudget,
                min: 1,
                max: MaximumCompilerWorkers)
            : 1;

        return (int)Math.Min(
            val1: Math.Min(
                val1: requested,
                val2: Environment.ProcessorCount),
            val2: memoryLimit);
    }

    private static void EnsureShaderWorkbench()
    {
        if (EnableStartupStatus)
        {
            GuestPreviewWindow.EnsureStarted();
        }
    }

    public static int VerifyShaderWorkbenchContracts()
    {
        var workers = ShaderCompilerWorkers;

        if (workers is < 1 or > MaximumCompilerWorkers || ShaderCompilerSlots.CurrentCount != workers)
        {
            throw new InvalidOperationException(message: "Shader compiler admission initialization contract failed.");
        }

        Console.WriteLine(value: $"[shader-cache-test] Compiler admission initialized: workers={workers}.");
        ShaderWorkbenchArtifact.VerifyContracts();
        ComputePipelineRecipe.Verify();
        NativeRasterRecipe.Verify();
        GuestPipelineDefinition.VerifyContracts();
        HostShaderBytecodeCache.Verify();

        return 0;
    }

    public static int CompileTrustedDxc(
        string compiler,
        string source,
        string profile,
        string cache,
        string output)
    {
        EnsureShaderWorkbench();
        ShaderCompilerSlots.Wait();

        try
        {
            return TrustedDxcCompiler.Compile(
                compilerPath: compiler,
                sourcePath: source,
                profile: profile,
                cacheRoot: cache,
                outputPath: output);
        }
        finally
        {
            ShaderCompilerSlots.Release();
        }
    }

    private static byte[]? ReadTranslatorFingerprint()
    {
        try
        {
            using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);

            var shaders = Path.Combine(
                path1: AppContext.BaseDirectory,
                path2: "IraRationis.Shaders.dll");

            var graphics = Path.Combine(
                path1: AppContext.BaseDirectory,
                path2: "IraRationis.Graphics.dll");

            if (File.Exists(path: shaders) && File.Exists(path: graphics))
            {
                using var a = File.OpenRead(path: shaders);
                using var b = File.OpenRead(path: graphics);
                hash.AppendData(data: SHA256.HashData(source: a));
                hash.AppendData(data: SHA256.HashData(source: b));
            }
            else if (Environment.ProcessPath is { } executable
                     && !string.Equals(
                         a: Path.GetFileNameWithoutExtension(path: executable),
                         b: "dotnet",
                         comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(path: executable);
                hash.AppendData(data: SHA256.HashData(source: stream));
            }
            else
            {
                return null;
            }

            return hash.GetHashAndReset();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string LowerBlockEncoderPersistent(
        string identity,
        NativeProgram program)
    {
        var fingerprint = TranslatorFingerprint.Value;

        if (!PersistentShaderCacheEnabled || fingerprint is null)
        {
            return Lower();
        }

        using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA256);
        hash.AppendData(data: "IRX-native-block-source-v1\0"u8);
        hash.AppendData(data: fingerprint);
        hash.AppendData(data: Convert.FromHexString(s: identity));
        var key = hash.GetHashAndReset();
        var directory = WorkbenchCacheDirectory(layer: "guest-translation-v1");

        var path = Path.Combine(
            path1: directory,
            path2: Convert.ToHexString(inArray: key) + ".irxsrc");

        var cached = ShaderWorkbenchArtifact.Read(
            path: path,
            key: key,
            magic: "IRXSRC01"u8,
            limit: 1024 * 1024);

        if (cached is not null)
        {
            using var hit = ShaderWork.Begin(
                operation: "translation-cache-hit",
                identity: identity,
                profile: "cs_5_1",
                workload: cached.Length);

            var source = Encoding.UTF8.GetString(bytes: cached);
            hit?.Complete();

            return source;
        }

        var result = Lower();
        var bytes = Encoding.UTF8.GetBytes(s: result);

        ShaderWorkbenchArtifact.Write(
            directory: directory,
            path: path,
            key: key,
            magic: "IRXSRC01"u8,
            payload: bytes,
            limit: 1024 * 1024);

        return result;

        string Lower()
        {
            using var operation = ShaderWork.Begin(
                operation: "RDNA2-lower/HLSL",
                identity: identity,
                profile: "cs_5_1",
                workload: program.Code.Length);

            var source = identity == Bc7BlockEncoderCompiler.ContainerHash
                ? Bc7BlockEncoderCompiler.Lower(program: program)
                : NativeBlockProgramCompiler.Lower(
                    containerHash: identity,
                    program: program);

            operation?.Complete();

            return source;
        }
    }

    private static string WorkbenchCacheDirectory(
        string layer)
    {
        var root = Environment.GetEnvironmentVariable(variable: "IRX_SHADER_WORK_CACHE_ROOT");

        if (string.IsNullOrWhiteSpace(value: root))
        {
            root = Path.Combine(
                path1: Environment.GetFolderPath(folder: Environment.SpecialFolder.LocalApplicationData),
                path2: "IraRationis",
                path3: "cache");
        }

        return Path.Combine(
            path1: root,
            path2: layer);
    }

    // Offline and runtime consume the same production HLSL, profile and bytecode cache reader.
    public static string PrepareCorpusShader(
        string identity,
        byte[] bytes,
        TextWriter report)
    {
        EnsureShaderWorkbench();

        // Verify the supplied identity before selecting or invoking a translator.
        if (Convert.ToHexString(inArray: SHA256.HashData(source: bytes)) != identity)
        {
            return "binding-or-native-refused";
        }

        if (FindExistingCorpusStage(identity: identity) is { } existing)
        {
            return PrepareExistingCorpusStage(
                bytes: bytes,
                profile: existing.Profile,
                source: existing.Source,
                report: report);
        }

        if (identity == DepthDownsampleCompiler.ContainerHash)
        {
            return DepthDownsampleCompiler.TryTranslate(
                    container: bytes,
                    source: out var depthSource)
                && depthSource is not null
                && CompilePersistentShader(
                    source: depthSource,
                    profile: "ps_5_1",
                    report: report,
                    requirePersistence: true) is not null
                    ? "bytecode-ready"
                    : "binding-or-native-refused";
        }

        if (identity == DepthDownsampleCompiler.VertexContainerHash)
        {
            return CompilePersistentShader(
                source: DepthDownsampleCompiler.VertexHostSource,
                profile: "vs_5_1",
                report: report,
                requirePersistence: true) is not null
                ? "bytecode-ready"
                : "compile-or-persistence-refused";
        }

        var lightingVertex = identity == LightingLookupCompiler.VertexHash;

        // Experimental pixel lowering is not a production readiness certificate.
        var lightingPixel = LightingLookupCompiler.FindPixelProgram(hash: identity);

        var lightingStage = lightingVertex || lightingPixel is not null;

        if (!lightingStage
            && !NativeBlockProgramCompiler.IsSupportedContainer(hash: identity)
            && identity != CapturedBlockEncoderCompiler.ContainerHash
            && identity != Bc7BlockEncoderCompiler.ContainerHash
            && !RegionSampleCompiler.IsSupportedContainer(identity: identity))
        {
            if (GuestStoreGpuEnabled
                && NativeBufferStoreCompiler.Translate(bytes) is { } storePlan
                && NativeStoreKernelCompiler.TryLower(storePlan, out var storeKernel))
            {
                return CompileGuestStoreBytecode(storeKernel, report, requirePersistence: true) is not null
                    ? "bytecode-ready" : "compile-or-persistence-refused";
            }

            if (Rdna2VertexFetchCompiler.TryPreparePixelStage(bytes) is { } fetchPixel)
            {
                return CompilePersistentShader(fetchPixel, "ps_5_1", report, requirePersistence: true) is not null
                    ? "bytecode-ready" : "compile-or-persistence-refused";
            }

            // Diagnostic artifacts cannot satisfy a production pipeline dependency.
            if (Environment.GetEnvironmentVariable(variable: "IRX_OFFLINE_PIXEL_DIAGNOSTICS") == "1"
                && NativeStraightLinePixelCompiler.FindOrTranslate(
                    identity: identity,
                    containerBytes: bytes) is { } experimental)
            {
                return CompilePersistentShader(
                    source: experimental.PixelSource,
                    profile: "ps_5_1",
                    report: report,
                    requirePersistence: true) is not null
                    ? "diagnostic-bytecode-ready"
                    : "diagnostic-compile-refused";
            }

            return "no-admitted-stage-translator";
        }

        var profile = lightingVertex
            ? "vs_5_1"
            : lightingStage
                ? "ps_5_1"
                : "cs_5_1";

        if (!HasSingleCorpusStage(
                bytes: bytes,
                profile: profile))
        {
            return "binding-or-native-refused";
        }

        using var preparation = ShaderWork.Begin(
            operation: "guest-stage-preparation",
            identity: identity,
            profile: profile,
            workload: bytes.Length);

        string source;

        if (lightingVertex)
        {
            source = LightingLookupCompiler.VertexSource;
        }
        else if (lightingStage && lightingPixel is not null)
        {
            source = lightingPixel.PixelSource;
        }
        else if (RegionSampleCompiler.IsSupportedContainer(identity: identity))
        {
            if (!RegionSampleCompiler.TryClassify(
                    container: bytes,
                    operation: out var operation))
            {
                return "binding-or-native-refused";
            }

            source = RegionSampleCompiler.GetHostSource(operation: operation);
        }
        else
        {
            if (!TryGetBlockEncoderLayout(
                    hash: identity,
                    shaderBytes: bytes,
                    layout: out var _))
            {
                return "binding-or-native-refused";
            }

            source = BlockEncoderTranslations[key: identity].Value.Source;
        }

        var ready = CompilePersistentShader(
            source: source,
            profile: profile,
            report: report,
            requirePersistence: true) is not null;

        if (ready)
        {
            preparation?.Complete();
        }

        return ready
            ? "bytecode-ready"
            : "compile-or-persistence-refused";
    }

    private static int CreateWorkbenchComputePipeline(
        D3D12_COMPUTE_PIPELINE_STATE_DESC* description,
        Guid* iid,
        void** pipeline)
    {
        EnsureShaderWorkbench();

        using var operation =
            ShaderWork.Begin(
                operation: "D3D12-compute-PSO",
                identity: string.Empty,
                profile: "cs",
                workload: checked((long)description->CS.BytecodeLength));

        var result = CreateCachedWorkbenchComputePipeline(
            description: description,
            iid: iid,
            pipeline: pipeline,
            hit: out var _);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchGraphicsPipeline(
        D3D12_GRAPHICS_PIPELINE_STATE_DESC* description,
        Guid* iid,
        void** pipeline)
    {
        EnsureShaderWorkbench();

        using var operation = ShaderWork.Begin(
            operation: "D3D12-graphics-PSO",
            identity: string.Empty,
            profile: "graphics",
            workload: checked((long)description->VS.BytecodeLength + (long)description->PS.BytecodeLength));

        var result = CreateCachedWorkbenchRasterPipeline(
            description: description,
            iid: iid,
            pipeline: pipeline);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchRootSignature(
        uint nodes,
        void* data,
        nuint size,
        Guid* iid,
        void** root)
    {
        EnsureShaderWorkbench();

        using var operation = ShaderWork.Begin(
            operation: "D3D12-root-signature",
            identity: string.Empty,
            profile: string.Empty,
            workload: checked((long)size));

        var result = (int)_host->CreateRootSignature(
            nodeMask: nodes,
            pBlobWithRootSignature: data,
            blobLengthInBytes: size,
            riid: iid,
            ppvRootSignature: root);

        if (result >= 0 && *root != null)
        {
            TagComputeRecipeRoot(
                root: (nint)(*root),
                nodes: nodes,
                bytes: data,
                size: size);

            operation?.Complete();
        }

        return result;
    }

    private static int SerializeWorkbenchRoot(
        D3D12_VERSIONED_ROOT_SIGNATURE_DESC* description,
        nint* blob,
        nint* errors)
    {
        EnsureShaderWorkbench();
        using var operation = ShaderWork.Begin(operation: "root-serialization");

        var result = SerializeRootNative(
            description: description,
            blob: blob,
            errors: errors);

        if (result >= 0 && *blob != 0)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchStreamPipeline(
        ID3D12Device2* device,
        D3D12_PIPELINE_STATE_STREAM_DESC* description,
        Guid* iid,
        void** pipeline,
        bool diagnostic = false)
    {
        EnsureShaderWorkbench();

        using var operation =
            ShaderWork.Begin(
                operation: "D3D12-stream-PSO",
                identity: string.Empty,
                profile: "stream",
                workload: checked((long)description->SizeInBytes));

        var result = CreateCachedWorkbenchRasterStream(
            device: device,
            description: description,
            iid: iid,
            pipeline: pipeline,
            diagnostic: diagnostic);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static void VerifyWorkbenchProbe(
        string identity,
        Action verify)
    {
        EnsureShaderWorkbench();

        using var operation = ShaderWork.Begin(
            operation: "GPU-validation",
            identity: identity);

        verify();
        operation?.Complete();
    }

    // Keep dependent initialization in one constructor, independent of partial-class
    // field ordering and automated member reordering.
    private static class ShaderCompilerAdmission
    {
        internal static readonly int WorkerCount;

        internal static readonly SemaphoreSlim Slots;

        static ShaderCompilerAdmission()
        {
            WorkerCount = ReadShaderCompilerWorkers();

            Slots = new SemaphoreSlim(
                initialCount: WorkerCount,
                maxCount: WorkerCount);
        }
    }
}
