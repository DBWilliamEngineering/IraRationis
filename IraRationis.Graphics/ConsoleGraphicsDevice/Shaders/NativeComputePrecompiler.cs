using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Device.Hardware;
using IraRationis.Shaders.Diagnostics;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Machine-local opt-in cache. Never import recipes or driver blobs from external sources.
    private static readonly Guid ComputeRecipeRootTag = new("bc4d37f0-fd37-43ce-a63b-015510c41621");
    private const int NativePsoBlobLimit = 16 * 1024 * 1024;
    private const int NativeRecipeShardEntries = 512;
    private const long NativeRecipeShardBytes = 64L << 20;
    private const int NativeWarmMaximumRecipes = 131072;
    private static long _nativePsoHits, _nativePsoMisses, _nativePsoRejected, _nativePsoStored;

    private static bool NativePsoCacheEnabled
    {
        get
        {
            return Environment.GetEnvironmentVariable("IRX_NATIVE_PSO_CACHE") == "1";
        }
    }

    private static void ReportNativePsoCache(string status, long observations)
    {
        if (observations <= 4 || (observations & (observations - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-NATIVE-PSO: status={status}; hits={Interlocked.Read(ref _nativePsoHits)}; misses={Interlocked.Read(ref _nativePsoMisses)}; rejected={Interlocked.Read(ref _nativePsoRejected)}; stored={Interlocked.Read(ref _nativePsoStored)}.");
        }
    }

    // Private data follows the COM root signature lifetime, unlike a dictionary keyed by native pointer.
    private static void TagComputeRecipeRoot(nint root, uint nodes, void* bytes, nuint size)
    {
        if (!NativePsoCacheEnabled || root == 0 || bytes == null || size == 0
            || size > ComputePipelineRecipe.RootLimit)
        {
            return;
        }

        try
        {
            var payload = new byte[checked((int)size + sizeof(uint))];
            BinaryPrimitives.WriteUInt32LittleEndian(payload, nodes);
            new ReadOnlySpan<byte>(bytes, (int)size).CopyTo(payload.AsSpan(sizeof(uint)));
            var tag = ComputeRecipeRootTag;
            fixed (byte* data = payload)
            {
                // ID3D12Object::SetPrivateData (slot 4). The object copies the bytes.
                _ = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, void*, int>)Slot(root, 4))(
                    root, &tag, (uint)payload.Length, data);
            }
        }
        catch (OutOfMemoryException)
        {
            // Cache metadata is optional; preserve successful native root creation.
        }
    }

    private static byte[]? ReadComputeRecipeRoot(nint root)
    {
        if (root == 0)
        {
            return null;
        }

        var tag = ComputeRecipeRootTag;
        uint size = 0;
        var read = (delegate* unmanaged[Stdcall]<nint, Guid*, uint*, void*, int>)Slot(root, 3);
        // First call obtains the required extent; absent private data is not a recipe.
        _ = read(root, &tag, &size, null);
        if (size <= sizeof(uint) || size > ComputePipelineRecipe.RootLimit + sizeof(uint))
        {
            return null;
        }

        var data = new byte[(int)size];
        fixed (byte* storage = data)
        {
            if (read(root, &tag, &size, storage) < 0 || size != data.Length)
            {
                return null;
            }
        }

        return data;
    }

    private static string ComputeRecipeDirectory
    {
        get
        {
            return WorkbenchCacheDirectory("native-compute-recipes-v1");
        }
    }

    private static string? ComputeBlobDirectory()
    {
        var adapter = HostGraphicsCapabilities.Current;

        return adapter is null
            ? null

            // DXGI adapter class separates typical GPU configurations. D3D12 itself is
            // authoritative for driver/machine compatibility and may reject any stale blob.
            : WorkbenchCacheDirectory($"native-compute-blobs-v1/{adapter.VendorId:X4}-{adapter.DeviceId:X4}");
    }

    private static string NativePsoPath(string root, string digest, string extension)
    {
        return Path.Combine(root, digest[..2], digest + extension);
    }

    private static void PersistNativePsoArtifact(string path, byte[] key, ReadOnlySpan<byte> magic,
        byte[] data, int limit)
    {
        // Reuse existing checked, hashed, atomic workbench storage; shard to avoid
        // a global directory scan. An existing valid entry never needs rewriting.
        if (ShaderWorkbenchArtifact.Read(path, key, magic, limit) is not null)
        {
            return;
        }

        lock (ShaderCacheShardLocks[key[0]])
        {
            if (ShaderWorkbenchArtifact.Read(path, key, magic, limit) is null)
            {
                ShaderWorkbenchArtifact.Write(Path.GetDirectoryName(path)!, path, key, magic,
                    data, limit, NativeRecipeShardBytes, NativeRecipeShardEntries);
            }
        }
    }

    private static byte[]? BuildComputeRecipe(D3D12_COMPUTE_PIPELINE_STATE_DESC* description)
    {
        if (description == null || description->CS.pShaderBytecode == null
            || description->CS.BytecodeLength < 4 || description->CS.BytecodeLength > ComputePipelineRecipe.ShaderLimit
            || description->CachedPSO.pCachedBlob != null || description->CachedPSO.CachedBlobSizeInBytes != 0)
        {
            return null;
        }

        var root = ReadComputeRecipeRoot((nint)description->pRootSignature);
        if (root is null)
        {
            return null;
        }

        var shader = new ReadOnlySpan<byte>(description->CS.pShaderBytecode, (int)description->CS.BytecodeLength);
        if (!shader.StartsWith("DXBC"u8))
        {
            return null;
        }

        return ComputePipelineRecipe.Encode(BinaryPrimitives.ReadUInt32LittleEndian(root), description->NodeMask,
            (uint)description->Flags, root.AsSpan(sizeof(uint)), shader);
    }

    private static byte[]? ReadNativePsoBlob(nint pipeline)
    {
        nint blob = 0;
        try
        {
            // ID3D12PipelineState::GetCachedBlob (slot 8), ID3DBlob slots 3/4.
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(pipeline, 8))(pipeline, &blob);
            if (hr < 0 || blob == 0)
            {
                return null;
            }

            var pointer = ((delegate* unmanaged[Stdcall]<nint, void*>)Slot(blob, 3))(blob);
            var size = ((delegate* unmanaged[Stdcall]<nint, nuint>)Slot(blob, 4))(blob);
            return pointer == null || size == 0 || size > NativePsoBlobLimit
                ? null : new ReadOnlySpan<byte>(pointer, (int)size).ToArray();
        }
        finally
        {
            if (blob != 0)
            {
                _ = HostRelease(blob);
            }
        }
    }

    private static int CreateCachedWorkbenchComputePipeline(D3D12_COMPUTE_PIPELINE_STATE_DESC* description,
        Guid* iid, void** pipeline, out bool hit, bool captureRecipe = true)
    {
        hit = false;
        if (!NativePsoCacheEnabled || iid == null || *iid != PipelineId || pipeline == null)
        {
            RequireWarmRecipe("compute", null, null);
            return (int)_host->CreateComputePipelineState(description, iid, pipeline);
        }

        byte[]? recipe = null;
        byte[]? key = null;
        string? blobPath = null;
        string? recipePath = null;
        byte[]? cached = null;
        try
        {
            recipe = BuildComputeRecipe(description);
            if (recipe is not null)
            {
                key = SHA256.HashData(recipe);
                var digest = Convert.ToHexString(key);
                recipePath = NativePsoPath(ComputeRecipeDirectory, digest, ".irxrecipe");
                var blobDirectory = ComputeBlobDirectory();
                if (blobDirectory is not null)
                {
                    blobPath = NativePsoPath(blobDirectory, digest, ".irxpso");
                    cached = ShaderWorkbenchArtifact.Read(blobPath, key, "IRXPSO01"u8, NativePsoBlobLimit);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            // Cache failures must not change the original creation path.
            recipe = null;
        }

        RequireWarmRecipe("compute", recipe is null ? null : key, cached);
        int result;
        if (recipe is not null && cached is not null)
        {
            var native = *description;
            fixed (byte* pointer = cached)
            {
                native.CachedPSO = new D3D12_CACHED_PIPELINE_STATE
                {
                    pCachedBlob = pointer,
                    CachedBlobSizeInBytes = (nuint)cached.Length
                };
                *pipeline = null;
                result = (int)_host->CreateComputePipelineState(&native, iid, pipeline);
            }

            if (result >= 0 && *pipeline != null)
            {
                hit = true;
                ReportNativePsoCache("hit", Interlocked.Increment(ref _nativePsoHits));

                if (!captureRecipe || recipePath is null || key is null)
                {
                    return result;
                }

                try
                {
                    PersistNativePsoArtifact(recipePath, key, "IRXREC01"u8, recipe, ComputePipelineRecipe.MaximumBytes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
                {
                    // Existing valid native PSO remains usable.
                }

                return result;
            }

            // Incompatible driver, adapter or invalid cache. Never treat cached failure as success.
            if (*pipeline != null)
            {
                _ = HostRelease(value: (nint)(*pipeline));
                *pipeline = null;
            }

            ReportNativePsoCache("driver-rejected", Interlocked.Increment(ref _nativePsoRejected));
            try { File.Delete(blobPath!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        RequireAcceptedCachedPipeline("compute");
        result = (int)_host->CreateComputePipelineState(description, iid, pipeline);

        if (recipe is null || key is null || result < 0 || *pipeline == null)
        {
            return result;
        }

        ReportNativePsoCache("miss", Interlocked.Increment(ref _nativePsoMisses));
        try
        {
            if (captureRecipe && recipePath is not null)
            {
                PersistNativePsoArtifact(recipePath, key, "IRXREC01"u8, recipe, ComputePipelineRecipe.MaximumBytes);
            }

            if (blobPath is not null && ReadNativePsoBlob((nint)(*pipeline)) is { } blob)
            {
                PersistNativePsoArtifact(blobPath, key, "IRXPSO01"u8, blob, NativePsoBlobLimit);

                if (ShaderWorkbenchArtifact.Read(blobPath, key, "IRXPSO01"u8, NativePsoBlobLimit) is not null)
                {
                    ReportNativePsoCache("stored", Interlocked.Increment(ref _nativePsoStored));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            // Native pipeline already created successfully. Persistence is best effort.
        }

        return result;
    }

    private static bool WarmComputeRecipe(string file, out bool hit)
    {
        hit = false;
        var name = Path.GetFileNameWithoutExtension(file);
        if (name.Length != 64)
        {
            return false;
        }

        byte[] key;
        try { key = Convert.FromHexString(name); }
        catch (FormatException) { return false; }
        var recipe = ShaderWorkbenchArtifact.Read(file, key, "IRXREC01"u8, ComputePipelineRecipe.MaximumBytes);
        if (recipe is null || !SHA256.HashData(recipe).AsSpan().SequenceEqual(key)
            || !ComputePipelineRecipe.TryDecode(recipe, out var rootNodes, out var nodes,
                out var flags, out var rootLength, out var shaderLength))
        {
            return false;
        }

        var rootId = new Guid("c54a6b66-72df-4ee8-8be5-a946a1429214");
        var pipelineId = PipelineId;
        void* root = null;
        void* pipeline = null;
        try
        {
            fixed (byte* bytes = recipe)
            {
                var hr = CreateWorkbenchRootSignature(rootNodes, bytes + ComputePipelineRecipe.HeaderBytes,
                    (nuint)rootLength, &rootId, &root);
                if (hr < 0 || root == null)
                {
                    return false;
                }

                var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    NodeMask = nodes,
                    Flags = (D3D12_PIPELINE_STATE_FLAGS)flags,
                    CS = new D3D12_SHADER_BYTECODE
                    {
                        pShaderBytecode = bytes + ComputePipelineRecipe.HeaderBytes + rootLength,
                        BytecodeLength = (nuint)shaderLength
                    }
                };
                hr = CreateCachedWorkbenchComputePipeline(&desc, &pipelineId, &pipeline, out hit, captureRecipe: false);
                return hr >= 0 && pipeline != null;
            }
        }
        finally
        {
            // No GPU execution is submitted. Keep only the serialized driver blob, not a resident PSO.
            if (pipeline != null) { _ = HostRelease((nint)pipeline); }
            if (root != null) { _ = HostRelease((nint)root); }
        }
    }

    public static int WarmNativeComputePipelines(TextWriter output)
    {
        if (!OperatingSystem.IsWindows() || !NativePsoCacheEnabled || _host != null)
        {
            output.WriteLine("Native pipeline warming requires a fresh Windows CLI process and an enabled local PSO cache.");
            return 2;
        }

        var directory = ComputeRecipeDirectory;
        if (!Directory.Exists(directory))
        {
            output.WriteLine("No captured host compute recipes. Run IRX with IRX_NATIVE_PSO_CACHE=1 to populate them.");
            return 3;
        }

        var files = Directory.EnumerateFiles(directory, "*.irxrecipe", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MaxRecursionDepth = 1,
            IgnoreInaccessible = false
        }).Take(NativeWarmMaximumRecipes + 1).Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0 || files.Length > NativeWarmMaximumRecipes)
        {
            output.WriteLine($"Native recipe inventory empty or over budget: {files.Length}.");
            return 3;
        }

        var hr = InitializeHost();
        if (hr < 0 || _host == null)
        {
            output.WriteLine($"Native device initialization failed: 0x{hr:X8}.");
            return 1;
        }

        EnsureShaderWorkbench();
        var done = 0;
        var ready = 0;
        var hits = 0;
        var failed = 0;
        var writer = TextWriter.Synchronized(output);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            const string batch = "Native compute PSOs";
            ShaderWork.BatchProgress(batch, 0, files.Length, 0);
            writer.WriteLine($"[pipeline-warm] total={files.Length}; workers={ShaderCompilerWorkers}; native compute PSOs only.");
            Parallel.ForEach(files, new ParallelOptions
            {
                MaxDegreeOfParallelism = ShaderCompilerWorkers,
                CancellationToken = cancellation.Token
            }, file =>
            {
                try
                {
                    using var scope = ShaderWork.Begin("native-compute-replay", Path.GetFileNameWithoutExtension(file), "cs");
                    if (WarmComputeRecipe(file, out var hit))
                    {
                        Interlocked.Increment(ref ready);
                        if (hit) { Interlocked.Increment(ref hits); }
                        scope?.Complete();
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                        writer.WriteLine($"[pipeline-warm] refused={Path.GetFileName(file)}");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or OverflowException or OutOfMemoryException)
                {
                    Interlocked.Increment(ref failed);
                    writer.WriteLine($"[pipeline-warm] failed={Path.GetFileName(file)}; {ex.Message}");
                }
                var complete = Interlocked.Increment(ref done);
                ShaderWork.BatchProgress(batch, complete, files.Length, Volatile.Read(ref ready));
                if ((complete & 63) == 0 || complete == files.Length)
                {
                    writer.WriteLine($"[pipeline-warm] {complete}/{files.Length}; native-ready={Volatile.Read(ref ready)}; cache-hits={Volatile.Read(ref hits)}; refused={Volatile.Read(ref failed)}");
                }
            });
            writer.WriteLine($"[pipeline-warm] processed={done}; native-ready={ready}; cache-hits={hits}; refused={failed}; driver-rejections={_nativePsoRejected}; blobs-stored={_nativePsoStored}; GPU-executed=not-measured");
            return failed == 0 && ready == files.Length ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            writer.WriteLine("Native warm-up cancelled; completed local cache entries remain available.");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            // CLI process is short-lived. The device remains valid for the workbench/UI until exit.
        }
    }
}
