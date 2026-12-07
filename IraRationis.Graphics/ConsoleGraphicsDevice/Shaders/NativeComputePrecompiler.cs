using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Device.Hardware;
using IraRationis.Shaders.Diagnostics;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int NativePsoBlobLimit = 16 * 1024 * 1024;

    private const int NativeRecipeShardEntries = 512;

    private const long NativeRecipeShardBytes = 64L << 20;

    private const int NativeWarmMaximumRecipes = 131072;

    // Machine-local opt-in cache. Never import recipes or driver blobs from external sources.
    private static readonly Guid ComputeRecipeRootTag = new(g: "bc4d37f0-fd37-43ce-a63b-015510c41621");

    private static long _nativePsoHits, _nativePsoMisses, _nativePsoRejected, _nativePsoStored;

    private static bool NativePsoCacheEnabled
    {
        get
        {
            return Environment.GetEnvironmentVariable(variable: "IRX_NATIVE_PSO_CACHE") == "1";
        }
    }

    private static string ComputeRecipeDirectory
    {
        get
        {
            return WorkbenchCacheDirectory(layer: "native-compute-recipes-v1");
        }
    }

    private static void ReportNativePsoCache(
        string status,
        long observations)
    {
        if (observations <= 4 || (observations & (observations - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] IRX-NATIVE-PSO: status={status}; hits={Interlocked.Read(location: ref _nativePsoHits)}; misses={Interlocked.Read(location: ref _nativePsoMisses)}; rejected={Interlocked.Read(location: ref _nativePsoRejected)}; stored={Interlocked.Read(location: ref _nativePsoStored)}.");
        }
    }

    // Private data follows the COM root signature lifetime, unlike a dictionary keyed by native pointer.
    private static void TagComputeRecipeRoot(
        nint root,
        uint nodes,
        void* bytes,
        nuint size)
    {
        if (!NativePsoCacheEnabled
            || root == 0
            || bytes == null
            || size == 0
            || size > ComputePipelineRecipe.RootLimit)
        {
            return;
        }

        try
        {
            var payload = new byte[checked((int)size + sizeof(uint))];

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: payload,
                value: nodes);

            new ReadOnlySpan<byte>(
                pointer: bytes,
                length: (int)size).CopyTo(destination: payload.AsSpan(start: sizeof(uint)));

            var tag = ComputeRecipeRootTag;

            fixed (byte* data = payload)
            {
                // ID3D12Object::SetPrivateData (slot 4). The object copies the bytes.
                _ = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, void*, int>)Slot(
                    value: root,
                    index: 4))(
                    root,
                    &tag,
                    (uint)payload.Length,
                    data);
            }
        }
        catch (OutOfMemoryException)
        {
            // Cache metadata is optional; preserve successful native root creation.
        }
    }

    private static byte[]? ReadComputeRecipeRoot(
        nint root)
    {
        if (root == 0)
        {
            return null;
        }

        var tag = ComputeRecipeRootTag;
        uint size = 0;

        var read = (delegate* unmanaged[Stdcall]<nint, Guid*, uint*, void*, int>)Slot(
            value: root,
            index: 3);

        // First call obtains the required extent; absent private data is not a recipe.
        _ = read(
            root,
            &tag,
            &size,
            null);

        if (size <= sizeof(uint) || size > ComputePipelineRecipe.RootLimit + sizeof(uint))
        {
            return null;
        }

        var data = new byte[(int)size];

        fixed (byte* storage = data)
        {
            if (read(
                    root,
                    &tag,
                    &size,
                    storage)
                < 0
                || size != data.Length)
            {
                return null;
            }
        }

        return data;
    }

    private static string? ComputeBlobDirectory()
    {
        var adapter = HostGraphicsCapabilities.Current;

        return adapter is null
            ? null
            : WorkbenchCacheDirectory(
                layer:
                $"native-compute-blobs-v2/{adapter.VendorId:X4}-{adapter.DeviceId:X4}/{adapter.PipelineDriverIdentity}");
    }

    private static string NativePsoPath(
        string root,
        string digest,
        string extension)
    {
        return Path.Combine(
            path1: root,
            path2: digest[..2],
            path3: digest + extension);
    }

    private static void PersistNativePsoArtifact(
        string path,
        byte[] key,
        ReadOnlySpan<byte> magic,
        byte[] data,
        int limit)
    {
        // Reuse existing checked, hashed, atomic workbench storage; shard to avoid
        // a global directory scan. An existing valid entry never needs rewriting.
        if (ShaderWorkbenchArtifact.Read(
                path: path,
                key: key,
                magic: magic,
                limit: limit) is not null)
        {
            return;
        }

        lock (ShaderCacheShardLocks[key[0]])
        {
            if (ShaderWorkbenchArtifact.Read(
                    path: path,
                    key: key,
                    magic: magic,
                    limit: limit) is null)
            {
                ShaderWorkbenchArtifact.Write(
                    directory: Path.GetDirectoryName(path: path)!,
                    path: path,
                    key: key,
                    magic: magic,
                    payload: data,
                    limit: limit,
                    byteLimit: NativeRecipeShardBytes,
                    entryLimit: NativeRecipeShardEntries);
            }
        }
    }

    private static byte[]? BuildComputeRecipe(
        D3D12_COMPUTE_PIPELINE_STATE_DESC* description)
    {
        if (description == null
            || description->CS.pShaderBytecode == null
            || description->CS.BytecodeLength < 4
            || description->CS.BytecodeLength > ComputePipelineRecipe.ShaderLimit
            || description->CachedPSO.pCachedBlob != null
            || description->CachedPSO.CachedBlobSizeInBytes != 0)
        {
            return null;
        }

        var root = ReadComputeRecipeRoot(root: (nint)description->pRootSignature);

        if (root is null)
        {
            return null;
        }

        var shader = new ReadOnlySpan<byte>(
            pointer: description->CS.pShaderBytecode,
            length: (int)description->CS.BytecodeLength);

        if (!shader.StartsWith(value: "DXBC"u8))
        {
            return null;
        }

        return ComputePipelineRecipe.Encode(
            rootNodes: BinaryPrimitives.ReadUInt32LittleEndian(source: root),
            nodes: description->NodeMask,
            flags: (uint)description->Flags,
            root: root.AsSpan(start: sizeof(uint)),
            shader: shader);
    }

    private static byte[]? ReadNativePsoBlob(
        nint pipeline)
    {
        nint blob = 0;

        try
        {
            // ID3D12PipelineState::GetCachedBlob (slot 8), ID3DBlob slots 3/4.
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(
                value: pipeline,
                index: 8))(
                pipeline,
                &blob);

            if (hr < 0 || blob == 0)
            {
                return null;
            }

            var pointer = ((delegate* unmanaged[Stdcall]<nint, void*>)Slot(
                value: blob,
                index: 3))(blob);

            var size = ((delegate* unmanaged[Stdcall]<nint, nuint>)Slot(
                value: blob,
                index: 4))(blob);

            return pointer == null || size == 0 || size > NativePsoBlobLimit
                ? null
                : new ReadOnlySpan<byte>(
                    pointer: pointer,
                    length: (int)size).ToArray();
        }
        finally
        {
            if (blob != 0)
            {
                _ = HostRelease(value: blob);
            }
        }
    }

    private static int CreateCachedWorkbenchComputePipeline(
        D3D12_COMPUTE_PIPELINE_STATE_DESC* description,
        Guid* iid,
        void** pipeline,
        out bool hit,
        bool captureRecipe = true)
    {
        hit = false;

        if (!NativePsoCacheEnabled || iid == null || *iid != PipelineId || pipeline == null)
        {
            RequireWarmRecipe(
                kind: "compute",
                key: null,
                cached: null);

            return _host->CreateComputePipelineState(
                pDesc: description,
                riid: iid,
                ppPipelineState: pipeline);
        }

        byte[]? recipe = null;
        byte[]? key = null;
        string? blobPath = null;
        string? recipePath = null;
        byte[]? cached = null;

        try
        {
            recipe = BuildComputeRecipe(description: description);

            if (recipe is not null)
            {
                key = SHA256.HashData(source: recipe);
                var digest = Convert.ToHexString(inArray: key);

                recipePath = NativePsoPath(
                    root: ComputeRecipeDirectory,
                    digest: digest,
                    extension: ".irxrecipe");

                var blobDirectory = ComputeBlobDirectory();

                if (blobDirectory is not null)
                {
                    blobPath = NativePsoPath(
                        root: blobDirectory,
                        digest: digest,
                        extension: ".irxpso");

                    cached = ShaderWorkbenchArtifact.Read(
                        path: blobPath,
                        key: key,
                        magic: "IRXPSO01"u8,
                        limit: NativePsoBlobLimit);
                }
            }
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or OutOfMemoryException)
        {
            // Cache failures must not change the original creation path.
            recipe = null;
        }

        RequireWarmRecipe(
            kind: "compute",
            key: recipe is null
                ? null
                : key,
            cached: cached);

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

                result = _host->CreateComputePipelineState(
                    pDesc: &native,
                    riid: iid,
                    ppPipelineState: pipeline);
            }

            if (result >= 0 && *pipeline != null)
            {
                hit = true;

                ReportNativePsoCache(
                    status: "hit",
                    observations: Interlocked.Increment(location: ref _nativePsoHits));

                if (!captureRecipe || recipePath is null || key is null)
                {
                    return result;
                }

                try
                {
                    PersistNativePsoArtifact(
                        path: recipePath,
                        key: key,
                        magic: "IRXREC01"u8,
                        data: recipe,
                        limit: ComputePipelineRecipe.MaximumBytes);
                }
                catch (Exception ex) when (ex is IOException
                                               or UnauthorizedAccessException
                                               or ArgumentException
                                               or OutOfMemoryException)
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

            ReportNativePsoCache(
                status: "driver-rejected",
                observations: Interlocked.Increment(location: ref _nativePsoRejected));

            try
            {
                File.Delete(path: blobPath!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        RequireAcceptedCachedPipeline(kind: "compute");

        result = _host->CreateComputePipelineState(
            pDesc: description,
            riid: iid,
            ppPipelineState: pipeline);

        if (recipe is null || key is null || result < 0 || *pipeline == null)
        {
            return result;
        }

        ReportNativePsoCache(
            status: "miss",
            observations: Interlocked.Increment(location: ref _nativePsoMisses));

        try
        {
            if (captureRecipe && recipePath is not null)
            {
                PersistNativePsoArtifact(
                    path: recipePath,
                    key: key,
                    magic: "IRXREC01"u8,
                    data: recipe,
                    limit: ComputePipelineRecipe.MaximumBytes);
            }

            if (blobPath is not null && ReadNativePsoBlob(pipeline: (nint)(*pipeline)) is { } blob)
            {
                PersistNativePsoArtifact(
                    path: blobPath,
                    key: key,
                    magic: "IRXPSO01"u8,
                    data: blob,
                    limit: NativePsoBlobLimit);

                if (ShaderWorkbenchArtifact.Read(
                        path: blobPath,
                        key: key,
                        magic: "IRXPSO01"u8,
                        limit: NativePsoBlobLimit) is not null)
                {
                    ReportNativePsoCache(
                        status: "stored",
                        observations: Interlocked.Increment(location: ref _nativePsoStored));
                }
            }
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or ArgumentException
                                       or OutOfMemoryException)
        {
            // Native pipeline already created successfully. Persistence is best effort.
        }

        return result;
    }

    private static bool WarmComputeRecipe(
        string file,
        out bool hit)
    {
        hit = false;
        var name = Path.GetFileNameWithoutExtension(path: file);

        if (name.Length != 64)
        {
            return false;
        }

        byte[] key;

        try
        {
            key = Convert.FromHexString(s: name);
        }
        catch (FormatException)
        {
            return false;
        }

        var recipe = ShaderWorkbenchArtifact.Read(
            path: file,
            key: key,
            magic: "IRXREC01"u8,
            limit: ComputePipelineRecipe.MaximumBytes);

        if (recipe is null
            || !SHA256
                .HashData(source: recipe)
                .AsSpan()
                .SequenceEqual(other: key)
            || !ComputePipelineRecipe.TryDecode(
                data: recipe,
                rootNodes: out var rootNodes,
                nodes: out var nodes,
                flags: out var flags,
                rootLength: out var rootLength,
                shaderLength: out var shaderLength))
        {
            return false;
        }

        var rootId = new Guid(g: "c54a6b66-72df-4ee8-8be5-a946a1429214");
        var pipelineId = PipelineId;
        void* root = null;
        void* pipeline = null;

        try
        {
            fixed (byte* bytes = recipe)
            {
                var hr = CreateWorkbenchRootSignature(
                    nodes: rootNodes,
                    data: bytes + ComputePipelineRecipe.HeaderBytes,
                    size: (nuint)rootLength,
                    iid: &rootId,
                    root: &root);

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

                hr = CreateCachedWorkbenchComputePipeline(
                    description: &desc,
                    iid: &pipelineId,
                    pipeline: &pipeline,
                    hit: out hit,
                    captureRecipe: false);

                return hr >= 0 && pipeline != null;
            }
        }
        finally
        {
            // No GPU execution is submitted. Keep only the serialized driver blob, not a resident PSO.
            if (pipeline != null)
            {
                _ = HostRelease(value: (nint)pipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }
        }
    }

    public static int WarmNativeComputePipelines(
        TextWriter output)
    {
        if (!OperatingSystem.IsWindows() || !NativePsoCacheEnabled || _host != null)
        {
            output.WriteLine(
                value: "Native pipeline warming requires a fresh Windows CLI process and an enabled local PSO cache.");

            return 2;
        }

        var directory = ComputeRecipeDirectory;

        if (!Directory.Exists(path: directory))
        {
            output.WriteLine(
                value: "No captured host compute recipes. Run IRX with IRX_NATIVE_PSO_CACHE=1 to populate them.");

            return 3;
        }

        var files = Directory
            .EnumerateFiles(
                path: directory,
                searchPattern: "*.irxrecipe",
                enumerationOptions: new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    MaxRecursionDepth = 1,
                    IgnoreInaccessible = false
                })
            .Take(count: NativeWarmMaximumRecipes + 1)
            .Order(comparer: StringComparer.Ordinal)
            .ToArray();

        if (files.Length == 0 || files.Length > NativeWarmMaximumRecipes)
        {
            output.WriteLine(value: $"Native recipe inventory empty or over budget: {files.Length}.");

            return 3;
        }

        var hr = InitializeHost();

        if (hr < 0 || _host == null)
        {
            output.WriteLine(value: $"Native device initialization failed: 0x{hr:X8}.");

            return 1;
        }

        EnsureShaderWorkbench();
        var done = 0;
        var ready = 0;
        var hits = 0;
        var failed = 0;
        var writer = TextWriter.Synchronized(writer: output);
        using var cancellation = new CancellationTokenSource();

        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        Console.CancelKeyPress += cancel;

        try
        {
            const string batch = "Native compute PSOs";

            ShaderWork.BatchProgress(
                batch: batch,
                done: 0,
                total: files.Length,
                ready: 0);

            writer.WriteLine(
                value:
                $"[pipeline-warm] total={files.Length}; workers={ShaderCompilerWorkers}; native compute PSOs only.");

            Parallel.ForEach(
                source: files,
                parallelOptions: new ParallelOptions
                {
                    MaxDegreeOfParallelism = ShaderCompilerWorkers,
                    CancellationToken = cancellation.Token
                },
                body: file =>
                {
                    try
                    {
                        using var scope = ShaderWork.Begin(
                            operation: "native-compute-replay",
                            identity: Path.GetFileNameWithoutExtension(path: file),
                            profile: "cs");

                        if (WarmComputeRecipe(
                                file: file,
                                hit: out var hit))
                        {
                            Interlocked.Increment(location: ref ready);

                            if (hit)
                            {
                                Interlocked.Increment(location: ref hits);
                            }

                            scope?.Complete();
                        }
                        else
                        {
                            Interlocked.Increment(location: ref failed);
                            writer.WriteLine(value: $"[pipeline-warm] refused={Path.GetFileName(path: file)}");
                        }
                    }
                    catch (Exception ex) when (ex is IOException
                                                   or UnauthorizedAccessException
                                                   or ArgumentException
                                                   or InvalidDataException
                                                   or OverflowException
                                                   or OutOfMemoryException)
                    {
                        Interlocked.Increment(location: ref failed);
                        writer.WriteLine(value: $"[pipeline-warm] failed={Path.GetFileName(path: file)}; {ex.Message}");
                    }

                    var complete = Interlocked.Increment(location: ref done);

                    ShaderWork.BatchProgress(
                        batch: batch,
                        done: complete,
                        total: files.Length,
                        ready: Volatile.Read(location: ref ready));

                    if ((complete & 63) == 0 || complete == files.Length)
                    {
                        writer.WriteLine(
                            value:
                            $"[pipeline-warm] {complete}/{files.Length}; native-ready={Volatile.Read(location: ref ready)}; cache-hits={Volatile.Read(location: ref hits)}; refused={Volatile.Read(location: ref failed)}");
                    }
                });

            writer.WriteLine(
                value:
                $"[pipeline-warm] processed={done}; native-ready={ready}; cache-hits={hits}; refused={failed}; driver-rejections={_nativePsoRejected}; blobs-stored={_nativePsoStored}; GPU-executed=not-measured");

            return failed == 0 && ready == files.Length
                ? 0
                : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            writer.WriteLine(value: "Native warm-up cancelled; completed local cache entries remain available.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;

            // CLI process is short-lived. The device remains valid for the workbench/UI until exit.
        }
    }
}
