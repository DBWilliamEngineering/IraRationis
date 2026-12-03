// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Graphics.Presentation;
using IraRationis.Graphics.Shaders;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const long CompilerMemoryBudget = 2L << 30;
    private const int MaximumCompilerWorkers = 8;
    private static readonly Lazy<byte[]?> TranslatorFingerprint = new(ReadTranslatorFingerprint);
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

    // Keep dependent initialization in one constructor, independent of partial-class
    // field ordering and automated member reordering.
    private static class ShaderCompilerAdmission
    {
        internal static readonly int WorkerCount;
        internal static readonly SemaphoreSlim Slots;

        static ShaderCompilerAdmission()
        {
            WorkerCount = ReadShaderCompilerWorkers();
            Slots = new SemaphoreSlim(WorkerCount, WorkerCount);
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
        var requested = 1;

        if (int.TryParse(Environment.GetEnvironmentVariable("IRX_SHADER_COMPILER_WORKERS"), out var parsed))
        {
            requested = Math.Clamp(parsed, 1, MaximumCompilerWorkers);
        }

        // Admission estimate, not a promise about native compiler allocations. Reserve 2 GiB for the host.
        var available = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var memoryLimit = available > CompilerMemoryBudget
            ? Math.Clamp((available - CompilerMemoryBudget) / CompilerMemoryBudget, 1, MaximumCompilerWorkers)
            : 1;

        return (int)Math.Min(Math.Min(requested, Environment.ProcessorCount), memoryLimit);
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
            throw new InvalidOperationException("Shader compiler admission initialization contract failed.");
        }

        Console.WriteLine($"[shader-cache-test] Compiler admission initialized: workers={workers}.");
        ShaderWorkbenchArtifact.VerifyContracts();
        HostShaderBytecodeCache.Verify();

        return 0;
    }

    public static int CompileTrustedDxc(string compiler, string source, string profile, string cache, string output)
    {
        EnsureShaderWorkbench();
        ShaderCompilerSlots.Wait();

        try
        {
            return TrustedDxcCompiler.Compile(compiler, source, profile, cache, output);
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
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var shaders = Path.Combine(AppContext.BaseDirectory, "IraRationis.Shaders.dll");
            var graphics = Path.Combine(AppContext.BaseDirectory, "IraRationis.Graphics.dll");

            if (File.Exists(shaders) && File.Exists(graphics))
            {
                using var a = File.OpenRead(shaders);
                using var b = File.OpenRead(graphics);
                hash.AppendData(SHA256.HashData(a));
                hash.AppendData(SHA256.HashData(b));
            }
            else if (Environment.ProcessPath is { } executable &&
                     !string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet",
                         StringComparison.OrdinalIgnoreCase))
            {
                using var stream = File.OpenRead(executable);
                hash.AppendData(SHA256.HashData(stream));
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

    private static string LowerNativeBlockPersistent(string identity, NativeProgram program)
    {
        var fingerprint = TranslatorFingerprint.Value;

        if (!PersistentShaderCacheEnabled || fingerprint is null)
        {
            return Lower();
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("IRX-native-block-source-v1\0"u8);
        hash.AppendData(fingerprint);
        hash.AppendData(Convert.FromHexString(identity));
        var key = hash.GetHashAndReset();
        var directory = WorkbenchCacheDirectory("guest-translation-v1");
        var path = Path.Combine(directory, Convert.ToHexString(key) + ".irxsrc");
        var cached = ShaderWorkbenchArtifact.Read(path, key, "IRXSRC01"u8, 1024 * 1024);

        if (cached is not null)
        {
            using var hit = ShaderWork.Begin("translation-cache-hit", identity, "cs_5_1", cached.Length);
            var source = Encoding.UTF8.GetString(cached);
            hit?.Complete();

            return source;
        }

        var result = Lower();
        var bytes = Encoding.UTF8.GetBytes(result);
        ShaderWorkbenchArtifact.Write(directory, path, key, "IRXSRC01"u8, bytes, 1024 * 1024);

        return result;

        string Lower()
        {
            using var operation = ShaderWork.Begin("RDNA2-lower/HLSL", identity, "cs_5_1", program.Code.Length);
            var source = NativeBlockProgramCompiler.Lower(identity, program);
            operation?.Complete();

            return source;
        }
    }

    private static string WorkbenchCacheDirectory(string layer)
    {
        var root = Environment.GetEnvironmentVariable("IRX_SHADER_WORK_CACHE_ROOT");

        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "IraRationis", "cache");
        }

        return Path.Combine(root, layer);
    }

    // Offline and runtime consume the same production HLSL, profile and bytecode cache reader.
    public static string PrepareCorpusShader(string identity, byte[] bytes, TextWriter report)
    {
        EnsureShaderWorkbench();

        if (!NativeBlockProgramCompiler.IsSupportedContainer(identity)
            && identity != CapturedBlockEncoderCompiler.ContainerHash &&
            identity != Bc7BlockEncoderCompiler.ContainerHash &&
            !RegionSampleCompiler.IsSupportedContainer(identity))
        {
            return "no-admitted-stage-translator";
        }

        if (Convert.ToHexString(SHA256.HashData(bytes)) != identity)
        {
            return "binding-or-native-refused";
        }

        using var preparation = ShaderWork.Begin("guest-stage-preparation", identity, "cs_5_1", bytes.Length);
        string source;

        if (RegionSampleCompiler.IsSupportedContainer(identity))
        {
            if (!RegionSampleCompiler.TryClassify(bytes, out var operation))
            {
                return "binding-or-native-refused";
            }

            source = RegionSampleCompiler.GetHostSource(operation);
        }
        else if (NativeBlockProgramCompiler.IsSupportedContainer(identity))
        {
            source = TranslateNativeBlock(identity, bytes).Source;
        }
        else if (identity == CapturedBlockEncoderCompiler.ContainerHash)
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));

            if (programs.Count != 1 || Convert.ToHexString(SHA256.HashData(programs[0].Code))
                != CapturedBlockEncoderCompiler.NativeHash ||
                !NativeTextureBlockLayout.TryRead(programs[0], out _))
            {
                return "binding-or-native-refused";
            }

            source = CapturedBlockEncoderCompiler.HostSource;
        }
        else if (identity == Bc7BlockEncoderCompiler.ContainerHash)
        {
            var programs = NativeProgramReader.Read(ShaderContainer.Parse(bytes));

            if (programs.Count != 1 || !Bc7BlockEncoderCompiler.Matches(programs[0]) ||
                !NativeTextureBlockLayout.TryRead(programs[0], out _))
            {
                return "binding-or-native-refused";
            }

            using var work = ShaderWork.Begin("RDNA2-lower/HLSL", identity, "cs_5_1", programs[0].Code.Length);
            source = Bc7BlockEncoderCompiler.Lower(programs[0]);
            work?.Complete();
        }
        else
        {
            return "no-admitted-stage-translator";
        }

        var ready = CompilePersistentShader(source, "cs_5_1", report, true) is not null;

        if (ready)
        {
            preparation?.Complete();
        }

        return ready ? "bytecode-ready" : "compile-or-persistence-refused";
    }

    // Complete compute identity: root serialization, compiled bytecode, node mask, flags and adapter LUID.
    // Cached blob compatibility is still checked by D3D12; no portable bytecode is removed on rejection.
    private static int CreateWorkbenchBlockPipeline(D3D12_COMPUTE_PIPELINE_STATE_DESC* description,
        Guid* iid, void** pipeline, byte[] rootBytes, byte[] code)
    {
        if (!PersistentShaderCacheEnabled)
        {
            return CreateWorkbenchComputePipeline(description, iid, pipeline);
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("IRX-block-compute-pso-v1\0"u8);
        hash.AppendData(SHA256.HashData(rootBytes));
        hash.AppendData(SHA256.HashData(code));
        Span<byte> state = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(state, description->NodeMask);
        BinaryPrimitives.WriteUInt32LittleEndian(state[4..], (uint)description->Flags);
        var luid = _host->GetAdapterLuid();
        BinaryPrimitives.WriteUInt32LittleEndian(state[8..], luid.LowPart);
        BinaryPrimitives.WriteInt32LittleEndian(state[12..], luid.HighPart);
        hash.AppendData(state);
        var key = hash.GetHashAndReset();
        var directory = WorkbenchCacheDirectory("compute-pso-v1");
        var path = Path.Combine(directory, Convert.ToHexString(key) + ".irxpso");
        const int limit = 16 * 1024 * 1024;
        var cached = ShaderWorkbenchArtifact.Read(path, key, "IRXPSO01"u8, limit);

        if (cached is not null)
        {
            int status;

            using (var work = ShaderWork.Begin("compute-PSO-cache-load", Convert.ToHexString(key), "cs", cached.Length))
            {
                fixed (byte* blob = cached)
                {
                    var candidate = *description;
                    candidate.CachedPSO = new D3D12_CACHED_PIPELINE_STATE
                        { pCachedBlob = blob, CachedBlobSizeInBytes = (nuint)cached.Length };
                    status = _host->CreateComputePipelineState(&candidate, iid, pipeline);
                }

                if (status >= 0 && *pipeline != null)
                {
                    work?.Complete();

                    return status;
                }
            }

            if (*pipeline != null)
            {
                ReleaseHostObject((nint)(*pipeline));
                *pipeline = null;
            }

            // Incompatible, corrupted or stale driver data: normal creation remains authoritative.
        }

        var result = CreateWorkbenchComputePipeline(description, iid, pipeline);

        if (result < 0 || *pipeline == null)
        {
            return result;
        }

        nint cacheBlob = 0;

        try
        {
            // ID3D12PipelineState::GetCachedBlob is vtable slot 8 (IUnknown + ID3D12Object + ID3D12DeviceChild).
            var pipelineHandle = (nint)(*pipeline);

            var status = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)
                Slot(pipelineHandle, 8))(pipelineHandle, &cacheBlob);

            if (status >= 0 && cacheBlob != 0)
            {
                var bytes = ReadShaderBlob(cacheBlob, limit);
                ShaderWorkbenchArtifact.Write(directory, path, key, "IRXPSO01"u8, bytes, limit);
            }
        }
        catch (InvalidDataException)
        {
            // Cache capture is optional. The normal PSO is already valid.
        }
        finally
        {
            ReleaseHostObject(cacheBlob);
        }

        return result;
    }

    private static int CreateWorkbenchComputePipeline(D3D12_COMPUTE_PIPELINE_STATE_DESC* description, Guid* iid,
        void** pipeline)
    {
        EnsureShaderWorkbench();
        using var operation =
            ShaderWork.Begin("D3D12-compute-PSO", "", "cs", checked((long)description->CS.BytecodeLength));
        var result = (int)_host->CreateComputePipelineState(description, iid, pipeline);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchGraphicsPipeline(D3D12_GRAPHICS_PIPELINE_STATE_DESC* description, Guid* iid,
        void** pipeline)
    {
        EnsureShaderWorkbench();
        using var operation = ShaderWork.Begin("D3D12-graphics-PSO", "", "graphics",
            checked((long)description->VS.BytecodeLength + (long)description->PS.BytecodeLength));
        var result = (int)_host->CreateGraphicsPipelineState(description, iid, pipeline);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchRootSignature(uint nodes, void* data, nuint size, Guid* iid, void** root)
    {
        EnsureShaderWorkbench();
        using var operation = ShaderWork.Begin("D3D12-root-signature", "", "", checked((long)size));
        var result = (int)_host->CreateRootSignature(nodes, data, size, iid, root);

        if (result >= 0 && *root != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int SerializeWorkbenchRoot(D3D12_VERSIONED_ROOT_SIGNATURE_DESC* description, nint* blob,
        nint* errors)
    {
        EnsureShaderWorkbench();
        using var operation = ShaderWork.Begin("root-serialization");
        var result = SerializeRootNative(description, blob, errors);

        if (result >= 0 && *blob != 0)
        {
            operation?.Complete();
        }

        return result;
    }

    private static int CreateWorkbenchStreamPipeline(ID3D12Device2* device,
        D3D12_PIPELINE_STATE_STREAM_DESC* description,
        Guid* iid, void** pipeline)
    {
        EnsureShaderWorkbench();
        using var operation =
            ShaderWork.Begin("D3D12-stream-PSO", "", "stream", checked((long)description->SizeInBytes));
        var result = (int)device->CreatePipelineState(description, iid, pipeline);

        if (result >= 0 && *pipeline != null)
        {
            operation?.Complete();
        }

        return result;
    }

    private static void VerifyWorkbenchProbe(string identity, Action verify)
    {
        EnsureShaderWorkbench();
        using var operation = ShaderWork.Begin("GPU-validation", identity);
        verify();
        operation?.Complete();
    }
}
