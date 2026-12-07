using System.Buffers.Binary;
using System.Security;
using System.Security.Cryptography;
using IraRationis.Graphics.Device.Hardware;
using IraRationis.Shaders.Diagnostics;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumAllNativeRecipes = 393216;

    private static readonly string[] NativeProductionKinds = ["compute", "graphics", "mesh"];

    private static long _rasterPsoHits, _rasterPsoRejected, _rasterPsoStored;

    private static readonly Lazy<HashSet<(string Kind, string Digest)>?> RequiredRuntimePipelines
        = new(valueFactory: ReadRuntimeRequiredPipelines);

    private static bool IsNativeWarmupRequired
    {
        get
        {
            return !string.IsNullOrWhiteSpace(
                value: Environment.GetEnvironmentVariable(variable: "IRX_REQUIRED_PSO_MANIFEST"));
        }
    }

    private static HashSet<(string Kind, string Digest)>? ReadRuntimeRequiredPipelines()
    {
        var path = Environment.GetEnvironmentVariable(variable: "IRX_REQUIRED_PSO_MANIFEST");

        if (string.IsNullOrWhiteSpace(value: path))
        {
            return null;
        }

        var expected =
            Environment.GetEnvironmentVariable(variable: "IRX_REQUIRED_PSO_MANIFEST_SHA256");

        return ReadRequiredPipelineSet(
            manifest: path,
            expectedDigest: expected);
    }

    private static void RequireWarmRecipe(
        string kind,
        byte[]? key,
        byte[]? cached)
    {
        if (!IsNativeWarmupRequired)
        {
            return;
        }

        var digest = key is null
            ? "unidentified"
            : Convert.ToHexString(inArray: key);

        if (cached is null
            || RequiredRuntimePipelines.Value is not { } required
            || !required.Contains(item: (kind, digest)))
        {
            Environment.FailFast(
                message:
                $"[graphics] IRX-PRELAUNCH: cold or undeclared {kind} PSO refused: {digest}. Rebuild the required pipeline inventory before gameplay.");
        }
    }

    private static void RequireAcceptedCachedPipeline(
        string kind)
    {
        if (IsNativeWarmupRequired)
        {
            Environment.FailFast(
                message:
                $"[graphics] IRX-PRELAUNCH: driver rejected a required cached {kind} PSO. Repeat offline warm-up; cold gameplay compilation refused.");
        }
    }

    private static string RasterRecipeDirectory(
        string kind)
    {
        return WorkbenchCacheDirectory(layer: $"native-{kind}-recipes-v1");
    }

    private static string? RasterBlobDirectory(
        string kind)
    {
        var adapter = HostGraphicsCapabilities.Current;

        return adapter is null
            ? null
            : WorkbenchCacheDirectory(
                layer:
                $"native-{kind}-blobs-v2/{adapter.VendorId:X4}-{adapter.DeviceId:X4}/{adapter.PipelineDriverIdentity}");
    }

    private static string RasterKind(
        int mode,
        NativeRasterRecipe.Part[] parts)
    {
        return mode == NativeRasterRecipe.Diagnostic
            ? "diagnostic"
            : parts.Any(predicate: static part => part.Kind == 25)
                ? "mesh"
                : "graphics";
    }

    private static RasterCapture? PrepareRasterCapture(
        byte[]? recipe)
    {
        if (recipe is null
            || !NativeRasterRecipe.TryDecode(
                bytes: recipe,
                mode: out var mode,
                parts: out var parts))
        {
            return null;
        }

        var kind = RasterKind(
            mode: mode,
            parts: parts);

        var key = SHA256.HashData(source: recipe);
        var digest = Convert.ToHexString(inArray: key);

        var recipePath = NativePsoPath(
            root: RasterRecipeDirectory(kind: kind),
            digest: digest,
            extension: ".irxraster");

        var directory = RasterBlobDirectory(kind: kind);

        var blobPath = directory is null
            ? null
            : NativePsoPath(
                root: directory,
                digest: digest,
                extension: ".irxpso");

        var cached = blobPath is null
            ? null
            : ShaderWorkbenchArtifact.Read(
                path: blobPath,
                key: key,
                magic: "IRXPSO02"u8,
                limit: NativePsoBlobLimit);

        return new RasterCapture(
            Kind: kind,
            Recipe: recipe,
            Key: key,
            RecipePath: recipePath,
            BlobPath: blobPath,
            Cached: cached);
    }

    private static bool RasterCacheException(
        Exception ex)
    {
        return ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidDataException
            or OverflowException
            or OutOfMemoryException
            or SecurityException;
    }

    private static void RejectRasterBlob(
        RasterCapture capture)
    {
        Interlocked.Increment(location: ref _rasterPsoRejected);

        if (capture.BlobPath is { } path)
        {
            try
            {
                File.Delete(path: path);
            }
            catch (Exception ex) when (RasterCacheException(ex: ex))
            {
            }
        }
    }

    private static void CompleteRasterCapture(
        RasterCapture capture,
        nint pipeline,
        bool hit,
        bool captureRecipe)
    {
        try
        {
            if (captureRecipe)
            {
                PersistNativePsoArtifact(
                    path: capture.RecipePath,
                    key: capture.Key,
                    magic: "IRXRAS01"u8,
                    data: capture.Recipe,
                    limit: NativeRasterRecipe.MaximumBytes);
            }

            if (hit)
            {
                Interlocked.Increment(location: ref _rasterPsoHits);

                return;
            }

            if (capture.BlobPath is { } path && ReadNativePsoBlob(pipeline: pipeline) is { } blob)
            {
                PersistNativePsoArtifact(
                    path: path,
                    key: capture.Key,
                    magic: "IRXPSO02"u8,
                    data: blob,
                    limit: NativePsoBlobLimit);

                if (ShaderWorkbenchArtifact.Read(
                        path: path,
                        key: capture.Key,
                        magic: "IRXPSO02"u8,
                        limit: NativePsoBlobLimit) is not null)
                {
                    Interlocked.Increment(location: ref _rasterPsoStored);
                }
            }
        }
        catch (Exception ex) when (RasterCacheException(ex: ex))
        {
            // The native PSO was already created; persistence must never invalidate it.
        }
    }

    private static void ReleaseFailedRasterPipeline(
        void** pipeline)
    {
        if (*pipeline != null)
        {
            _ = HostRelease(value: (nint)(*pipeline));
            *pipeline = null;
        }
    }

    private static int CreateRasterLegacyWithCache(
        D3D12_GRAPHICS_PIPELINE_STATE_DESC* description,
        Guid* iid,
        void** pipeline,
        RasterCapture? capture,
        out bool hit,
        bool captureRecipe)
    {
        hit = false;

        RequireWarmRecipe(
            kind: capture?.Kind ?? "graphics",
            key: capture?.Key,
            cached: capture?.Cached);

        int result;

        if (capture?.Cached is { } cached)
        {
            var desc = *description;

            fixed (byte* data = cached)
            {
                desc.CachedPSO = new D3D12_CACHED_PIPELINE_STATE
                    { pCachedBlob = data, CachedBlobSizeInBytes = (nuint)cached.Length };

                *pipeline = null;

                result = _host->CreateGraphicsPipelineState(
                    pDesc: &desc,
                    riid: iid,
                    ppPipelineState: pipeline);
            }

            if (result >= 0 && *pipeline != null)
            {
                hit = true;

                CompleteRasterCapture(
                    capture: capture,
                    pipeline: (nint)(*pipeline),
                    hit: hit,
                    captureRecipe: captureRecipe);

                return result;
            }

            ReleaseFailedRasterPipeline(pipeline: pipeline);
            RejectRasterBlob(capture: capture);
            RequireAcceptedCachedPipeline(kind: capture.Kind);
        }

        result = _host->CreateGraphicsPipelineState(
            pDesc: description,
            riid: iid,
            ppPipelineState: pipeline);

        if (capture is not null && result >= 0 && *pipeline != null)
        {
            CompleteRasterCapture(
                capture: capture,
                pipeline: (nint)(*pipeline),
                hit: hit,
                captureRecipe: captureRecipe);
        }

        return result;
    }

    private static int CreateRasterStreamWithCache(
        ID3D12Device2* device,
        D3D12_PIPELINE_STATE_STREAM_DESC* description,
        Guid* iid,
        void** pipeline,
        RasterCapture? capture,
        out bool hit,
        bool captureRecipe)
    {
        hit = false;

        RequireWarmRecipe(
            kind: capture?.Kind ?? "stream",
            key: capture?.Key,
            cached: capture?.Cached);

        int result;

        if (capture?.Cached is { } cached
            && description->SizeInBytes <= 4096
            && (description->SizeInBytes & 7U) == 0)
        {
            // Original pointers remain live for this synchronous API call. Only the
            // cached-PSO subobject is appended; no guest bytes are introduced.
            var words = stackalloc ulong[515];
            var stream = (byte*)words;
            var length = (int)description->SizeInBytes;

            new ReadOnlySpan<byte>(
                pointer: description->pPipelineStateSubobjectStream,
                length: length).CopyTo(
                destination: new Span<byte>(
                    pointer: stream,
                    length: length));

            new Span<byte>(
                pointer: stream + length,
                length: 24).Clear();

            *(uint*)(stream + length) = 19;

            fixed (byte* data = cached)
            {
                *(D3D12_CACHED_PIPELINE_STATE*)(stream + length + 8) = new D3D12_CACHED_PIPELINE_STATE
                    { pCachedBlob = data, CachedBlobSizeInBytes = (nuint)cached.Length };

                var desc = new D3D12_PIPELINE_STATE_STREAM_DESC
                    { pPipelineStateSubobjectStream = stream, SizeInBytes = (nuint)(length + 24) };

                *pipeline = null;

                result = device->CreatePipelineState(
                    pDesc: &desc,
                    riid: iid,
                    ppPipelineState: pipeline);
            }

            if (result >= 0 && *pipeline != null)
            {
                hit = true;

                CompleteRasterCapture(
                    capture: capture,
                    pipeline: (nint)(*pipeline),
                    hit: hit,
                    captureRecipe: captureRecipe);

                return result;
            }

            ReleaseFailedRasterPipeline(pipeline: pipeline);
            RejectRasterBlob(capture: capture);
            RequireAcceptedCachedPipeline(kind: capture.Kind);
        }

        RequireAcceptedCachedPipeline(kind: capture?.Kind ?? "stream");

        result = device->CreatePipelineState(
            pDesc: description,
            riid: iid,
            ppPipelineState: pipeline);

        if (capture is not null && result >= 0 && *pipeline != null)
        {
            CompleteRasterCapture(
                capture: capture,
                pipeline: (nint)(*pipeline),
                hit: hit,
                captureRecipe: captureRecipe);
        }

        return result;
    }

    private static int CreateCachedWorkbenchRasterPipeline(
        D3D12_GRAPHICS_PIPELINE_STATE_DESC* description,
        Guid* iid,
        void** pipeline)
    {
        if (!NativePsoCacheEnabled || description == null || iid == null || *iid != PipelineId || pipeline == null)
        {
            RequireWarmRecipe(
                kind: "graphics",
                key: null,
                cached: null);

            return _host->CreateGraphicsPipelineState(
                pDesc: description,
                riid: iid,
                ppPipelineState: pipeline);
        }

        RasterCapture? capture = null;

        try
        {
            capture = PrepareRasterCapture(
                recipe: NativeRasterRecipe.CaptureLegacy(
                    desc: description,
                    readRoot: ReadComputeRecipeRoot));
        }
        catch (Exception ex) when (RasterCacheException(ex: ex))
        {
        }

        return CreateRasterLegacyWithCache(
            description: description,
            iid: iid,
            pipeline: pipeline,
            capture: capture,
            hit: out var _,
            captureRecipe: true);
    }

    private static int CreateCachedWorkbenchRasterStream(
        ID3D12Device2* device,
        D3D12_PIPELINE_STATE_STREAM_DESC* description,
        Guid* iid,
        void** pipeline,
        bool diagnostic)
    {
        if (!NativePsoCacheEnabled || description == null || iid == null || *iid != PipelineId || pipeline == null)
        {
            RequireWarmRecipe(
                kind: "stream",
                key: null,
                cached: null);

            return device->CreatePipelineState(
                pDesc: description,
                riid: iid,
                ppPipelineState: pipeline);
        }

        RasterCapture? capture = null;

        try
        {
            capture = PrepareRasterCapture(
                recipe: NativeRasterRecipe.CaptureStream(
                    desc: description,
                    readRoot: ReadComputeRecipeRoot,
                    diagnostic: diagnostic));
        }
        catch (Exception ex) when (RasterCacheException(ex: ex))
        {
        }

        return CreateRasterStreamWithCache(
            device: device,
            description: description,
            iid: iid,
            pipeline: pipeline,
            capture: capture,
            hit: out var _,
            captureRecipe: true);
    }

    private static bool WarmRasterRecipe(
        NativeWarmJob job,
        out bool hit)
    {
        hit = false;
        var key = Convert.FromHexString(s: job.Digest);

        var recipe = ShaderWorkbenchArtifact.Read(
            path: job.Path,
            key: key,
            magic: "IRXRAS01"u8,
            limit: NativeRasterRecipe.MaximumBytes);

        if (recipe is null
            || !SHA256
                .HashData(source: recipe)
                .AsSpan()
                .SequenceEqual(other: key)
            || !NativeRasterRecipe.TryDecode(
                bytes: recipe,
                mode: out var mode,
                parts: out var parts)
            || RasterKind(
                mode: mode,
                parts: parts)
            != job.Kind)
        {
            return false;
        }

        var capture = PrepareRasterCapture(recipe: recipe);

        if (capture is null)
        {
            return false;
        }

        var rootData = parts.Single(predicate: static part => part.Kind == 0)
            .Data;

        var rootId = new Guid(g: "c54a6b66-72df-4ee8-8be5-a946a1429214");
        var pipelineId = PipelineId;
        void* root = null;
        void* pipeline = null;
        void* device2 = null;
        using var arena = new NativeRasterRecipe.Arena();

        try
        {
            fixed (byte* bytes = rootData)
            {
                var hr = (int)_host->CreateRootSignature(
                    nodeMask: BinaryPrimitives.ReadUInt32LittleEndian(source: rootData),
                    pBlobWithRootSignature: bytes + 4,
                    blobLengthInBytes: (nuint)(rootData.Length - 4),
                    riid: &rootId,
                    ppvRootSignature: &root);

                if (hr < 0 || root == null)
                {
                    return false;
                }
            }

            if (mode == NativeRasterRecipe.Legacy)
            {
                var desc = NativeRasterRecipe.RestoreLegacy(
                    parts: parts,
                    root: root,
                    arena: arena);

                return CreateRasterLegacyWithCache(
                        description: &desc,
                        iid: &pipelineId,
                        pipeline: &pipeline,
                        capture: capture,
                        hit: out hit,
                        captureRecipe: false)
                    >= 0
                    && pipeline != null;
            }

            var id = new Guid(g: "30baa41e-b15b-475c-a0bb-1af5c5b64328");

            if ((int)_host->QueryInterface(
                    riid: &id,
                    ppvObject: &device2)
                < 0
                || device2 == null)
            {
                return false;
            }

            var stream = NativeRasterRecipe.RestoreStream(
                parts: parts,
                root: root,
                arena: arena,
                cached: null);

            return CreateRasterStreamWithCache(
                    device: (ID3D12Device2*)device2,
                    description: &stream,
                    iid: &pipelineId,
                    pipeline: &pipeline,
                    capture: capture,
                    hit: out hit,
                    captureRecipe: false)
                >= 0
                && pipeline != null;
        }
        finally
        {
            if (pipeline != null)
            {
                _ = HostRelease(value: (nint)pipeline);
            }

            if (root != null)
            {
                _ = HostRelease(value: (nint)root);
            }

            if (device2 != null)
            {
                _ = HostRelease(value: (nint)device2);
            }
        }
    }

    private static bool ValidWarmDigest(
        string digest)
    {
        return digest.Length == 64 && digest.All(predicate: static c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    }

    private static Dictionary<(string Kind, string Digest), NativeWarmJob> DiscoverNativeWarmJobs(
        bool diagnostics)
    {
        var jobs = new Dictionary<(string Kind, string Digest), NativeWarmJob>();

        var kinds = diagnostics
            ? new[] { "diagnostic" }
            : NativeProductionKinds;

        foreach (var kind in kinds)
        {
            var directory = kind == "compute"
                ? ComputeRecipeDirectory
                : RasterRecipeDirectory(kind: kind);

            if (!Directory.Exists(path: directory))
            {
                continue;
            }

            var extension = kind == "compute"
                ? ".irxrecipe"
                : ".irxraster";

            foreach (var path in Directory.EnumerateFiles(
                         path: directory,
                         searchPattern: "*" + extension,
                         enumerationOptions: new EnumerationOptions
                         {
                             RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
                             MaxRecursionDepth = 1, IgnoreInaccessible = false
                         }))
            {
                var digest = Path.GetFileNameWithoutExtension(path: path);

                if (!ValidWarmDigest(digest: digest))
                {
                    throw new InvalidDataException(message: $"Invalid recipe filename: {path}");
                }

                if (!jobs.TryAdd(
                        key: (kind, digest),
                        value: new NativeWarmJob(
                            Kind: kind,
                            Digest: digest,
                            Path: path)))
                {
                    throw new InvalidDataException(message: $"Duplicate recipe identity: {kind} {digest}");
                }

                if (jobs.Count > MaximumAllNativeRecipes)
                {
                    throw new InvalidDataException(message: "Native recipe inventory budget exceeded.");
                }
            }
        }

        return jobs;
    }

    private static HashSet<(string Kind, string Digest)> ReadRequiredPipelineSet(
        string manifest,
        string? expectedDigest = null)
    {
        if (new FileInfo(fileName: manifest).Length > 32 * 1024 * 1024)
        {
            throw new InvalidDataException(message: "Required PSO manifest exceeds size budget.");
        }

        var bytes = File.ReadAllBytes(path: manifest);

        if (bytes.Length > 32 * 1024 * 1024
            || (expectedDigest is not null
                && !string.Equals(
                    a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
                    b: expectedDigest,
                    comparisonType: StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(message: "Required PSO manifest changed or exceeded budget.");
        }

        using var stream = new MemoryStream(
            buffer: bytes,
            writable: false);

        using var reader = new StreamReader(stream: stream);

        if (reader.ReadLine() != "kind\tsha256")
        {
            throw new InvalidDataException(message: "Required PSO manifest header invalid.");
        }

        var required = new HashSet<(string Kind, string Digest)>();
        string? line;

        while ((line = reader.ReadLine()) is not null)
        {
            var fields = line.Split(separator: '\t');

            if (fields.Length != 2
                || !NativeProductionKinds.Contains(value: fields[0])
                || !ValidWarmDigest(digest: fields[1])
                || !required.Add(item: (fields[0], fields[1]))
                || required.Count > MaximumAllNativeRecipes)
            {
                throw new InvalidDataException(message: "Invalid or duplicate required PSO manifest identity.");
            }
        }

        if (required.Count == 0)
        {
            throw new InvalidDataException(message: "Required PSO inventory is empty.");
        }

        return required;
    }

    private static NativeWarmJob[] SelectNativeWarmJobs(
        Dictionary<(string Kind, string Digest), NativeWarmJob> jobs,
        string? manifest,
        TextWriter output)
    {
        if (manifest is null)
        {
            return jobs
                .Values.OrderBy(
                    keySelector: static job => job.Kind,
                    comparer: StringComparer.Ordinal)
                .ThenBy(
                    keySelector: static job => job.Digest,
                    comparer: StringComparer.Ordinal)
                .ToArray();
        }

        // Explicit required host-recipe set. Its producer must establish title coverage.
        var required = ReadRequiredPipelineSet(manifest: manifest);
        var selected = new List<NativeWarmJob>(capacity: required.Count);
        var missing = 0;

        foreach (var identity in required)
        {
            if (jobs.TryGetValue(
                    key: identity,
                    value: out var job))
            {
                selected.Add(item: job);
            }
            else if (++missing <= 32)
            {
                output.WriteLine(value: $"[pipeline-warm] required-missing={identity.Kind}/{identity.Digest}");
            }
        }

        if (missing != 0)
        {
            throw new InvalidDataException(
                message: $"Required PSO inventory incomplete: required={required.Count}; missing={missing}.");
        }

        return selected.ToArray();
    }

    private static bool HasPersistedNativeBlob(
        NativeWarmJob job)
    {
        var directory = job.Kind == "compute"
            ? ComputeBlobDirectory()
            : RasterBlobDirectory(kind: job.Kind);

        if (directory is null)
        {
            return false;
        }

        var path = NativePsoPath(
            root: directory,
            digest: job.Digest,
            extension: ".irxpso");

        return ShaderWorkbenchArtifact.Read(
            path: path,
            key: Convert.FromHexString(s: job.Digest),
            magic: job.Kind == "compute"
                ? "IRXPSO01"u8
                : "IRXPSO02"u8,
            limit: NativePsoBlobLimit) is not null;
    }

    public static int WriteNativePipelineInventory(
        TextWriter output)
    {
        var jobs = DiscoverNativeWarmJobs(diagnostics: false);
        output.WriteLine(value: "kind\tsha256");

        foreach (var job in jobs
                     .Values.OrderBy(
                         keySelector: static j => j.Kind,
                         comparer: StringComparer.Ordinal)
                     .ThenBy(
                         keySelector: static j => j.Digest,
                         comparer: StringComparer.Ordinal))
        {
            output.WriteLine(value: $"{job.Kind}\t{job.Digest}");
        }

        return 0;
    }

    public static int WarmAllNativePipelines(
        TextWriter output,
        string? requiredManifest = null,
        bool diagnostics = false)
    {
        if (!OperatingSystem.IsWindows()
            || !NativePsoCacheEnabled
            || _host != null
            || (diagnostics && requiredManifest is not null))
        {
            output.WriteLine(
                value: "Native pipeline warming requires a fresh Windows CLI process and a local PSO cache.");

            return 2;
        }

        var jobs = SelectNativeWarmJobs(
            jobs: DiscoverNativeWarmJobs(diagnostics: diagnostics),
            manifest: requiredManifest,
            output: output);

        if (jobs.Length == 0)
        {
            output.WriteLine(value: "[pipeline-warm] native recipe inventory is empty.");

            return 3;
        }

        var hr = InitializeHost();

        if (hr < 0 || _host == null)
        {
            output.WriteLine(value: $"Native device initialization failed: 0x{hr:X8}.");

            return 1;
        }

        EnsureShaderWorkbench();
        var writer = TextWriter.Synchronized(writer: output);
        var done = 0;
        var ready = 0;
        var hits = 0;
        var failures = 0;
        var perKind = new int[4];
        var perReady = new int[4];

        static int Index(
            string kind)
        {
            return kind switch { "compute" => 0, "graphics" => 1, "mesh" => 2, var _ => 3 };
        }

        foreach (var job in jobs)
        {
            perKind[Index(kind: job.Kind)]++;
        }

        const string batch = "Native pipeline PSOs";

        ShaderWork.BatchProgress(
            batch: batch,
            done: 0,
            total: jobs.Length,
            ready: 0);

        writer.WriteLine(
            value:
            $"[pipeline-warm] total={jobs.Length}; compute={perKind[0]}; graphics={perKind[1]}; mesh={perKind[2]}; diagnostic={perKind[3]}; workers={ShaderCompilerWorkers}; required-manifest={requiredManifest is not null}");

        using var cancellation = new CancellationTokenSource();

        ConsoleCancelEventHandler cancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation!.Cancel();
        };

        Console.CancelKeyPress += cancel;

        try
        {
            Parallel.ForEach(
                source: jobs,
                parallelOptions: new ParallelOptions
                    { MaxDegreeOfParallelism = ShaderCompilerWorkers, CancellationToken = cancellation.Token },
                body: job =>
                {
                    try
                    {
                        using var scope = ShaderWork.Begin(
                            operation: "native-pipeline-replay",
                            identity: job.Digest,
                            profile: job.Kind);

                        bool hit;

                        var success = job.Kind == "compute"
                            ? WarmComputeRecipe(
                                file: job.Path,
                                hit: out hit)
                            : WarmRasterRecipe(
                                job: job,
                                hit: out hit);

                        if (success)
                        {
                            Interlocked.Increment(location: ref perReady[Index(kind: job.Kind)]);
                            Interlocked.Increment(location: ref ready);

                            if (hit)
                            {
                                Interlocked.Increment(location: ref hits);
                            }

                            scope?.Complete();
                        }
                        else
                        {
                            Interlocked.Increment(location: ref failures);
                            writer.WriteLine(value: $"[pipeline-warm] refused={job.Kind}/{job.Digest}");
                        }
                    }
                    catch (Exception ex) when (RasterCacheException(ex: ex) || ex is FormatException)
                    {
                        Interlocked.Increment(location: ref failures);
                        writer.WriteLine(value: $"[pipeline-warm] failed={job.Kind}/{job.Digest}; {ex.Message}");
                    }

                    var complete = Interlocked.Increment(location: ref done);

                    ShaderWork.BatchProgress(
                        batch: batch,
                        done: complete,
                        total: jobs.Length,
                        ready: Volatile.Read(location: ref ready));

                    if ((complete & 63) == 0 || complete == jobs.Length)
                    {
                        writer.WriteLine(
                            value:
                            $"[pipeline-warm] {complete}/{jobs.Length}; native-ready={Volatile.Read(location: ref ready)}; cache-hits={Volatile.Read(location: ref hits)}; refused={Volatile.Read(location: ref failures)}");
                    }
                });

            writer.WriteLine(
                value:
                $"[pipeline-warm] processed={done}; native-ready={ready}; compute-ready={perReady[0]}; graphics-ready={perReady[1]}; mesh-ready={perReady[2]}; diagnostic-ready={perReady[3]}; cache-hits={hits}; refused={failures}; raster-driver-rejections={_rasterPsoRejected}; raster-blobs-stored={_rasterPsoStored}; GPU-executed=not-measured");

            if (requiredManifest is not null && failures == 0 && ready == jobs.Length)
            {
                // Verify again after all writes: shard eviction can remove a previously
                // warmed blob. A driver that cannot export blobs cannot satisfy this policy.
                var persisted = 0;

                foreach (var job in jobs)
                {
                    cancellation.Token.ThrowIfCancellationRequested();

                    if (HasPersistedNativeBlob(job: job))
                    {
                        persisted++;
                    }
                }

                writer.WriteLine(value: $"[pipeline-warm] required-persisted={persisted}/{jobs.Length}");

                if (persisted != jobs.Length)
                {
                    return 1;
                }
            }

            return failures == 0 && ready == jobs.Length
                ? 0
                : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            writer.WriteLine(value: "Native PSO preparation cancelled; valid local cache entries retained.");

            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private sealed record RasterCapture(
        string Kind,
        byte[] Recipe,
        byte[] Key,
        string RecipePath,
        string? BlobPath,
        byte[]? Cached);

    private sealed record NativeWarmJob(
        string Kind,
        string Digest,
        string Path);
}
