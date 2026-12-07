using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int NativeStoreKernelInventoryLimit = 100000;

    // An isolated host-ABI compiler. These PSOs are not full guest pipeline translations.
    // They must not inflate the production guest PSO readiness counter.
    public static int PrepareNativeStoreKernels(
        string inventory,
        string cache,
        string reportPath,
        TextWriter output)
    {
        if (!OperatingSystem.IsWindows() || _host != null || IsNativeWarmupRequired)
        {
            output.WriteLine("Store kernel preparation requires a fresh Windows CLI process outside strict runtime preparation.");
            return 2;
        }

        inventory = Path.GetFullPath(inventory);
        reportPath = Path.GetFullPath(reportPath);
        cache = Path.Combine(Path.GetFullPath(cache), "normalized-store-kernels-v1");

        if (!Directory.Exists(inventory)
            || (File.GetAttributes(inventory) & FileAttributes.ReparsePoint) != 0
            || !string.Equals(Path.GetExtension(reportPath), ".tsv", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("Expected a local captured shader directory and a new TSV report.");
            return 2;
        }

        var files = Directory.EnumerateFiles(inventory, "*.cdxil", new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }).Take(NativeStoreKernelInventoryLimit + 1).ToArray();

        if (files.Length is 0 or > NativeStoreKernelInventoryLimit)
        {
            output.WriteLine($"Store kernel inventory count is invalid: {files.Length}.");
            return 3;
        }

        Array.Sort(files, StringComparer.Ordinal);
        Directory.CreateDirectory(cache);
        Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);
        using var report = new StreamWriter(new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        report.WriteLine("containerSha256\tkernelSha256\tlayout\tstatus\tcacheHit");

        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_DISK_CACHE", "1");
        Environment.SetEnvironmentVariable("IRX_SHADER_WORK_CACHE_ROOT", cache);
        Environment.SetEnvironmentVariable("IRX_HOST_SHADER_CACHE_DIR", Path.Combine(cache, "host-shaders-v1"));
        Environment.SetEnvironmentVariable("IRX_NATIVE_PSO_CACHE", "1");

        var hr = InitializeHost();

        if (hr < 0 || _host == null)
        {
            output.WriteLine($"Host device initialization failed: 0x{hr:X8}.");
            return 1;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, args) =>
        {
            args.Cancel = true;
            cancellation.Cancel();
        };

        var gate = new Lock();
        var writer = TextWriter.Synchronized(output);
        var kernels = new ConcurrentDictionary<string, Lazy<NativeStoreKernelResult>>(StringComparer.Ordinal);
        var processed = 0;
        var admitted = 0;
        var ready = 0;
        var invalid = 0;
        var unsupported = 0;
        var failed = 0;
        nint scalarRoot = 0;
        nint indexedRoot = 0;
        Console.CancelKeyPress += cancel;

        try
        {
            scalarRoot = CreateStoreKernelRoot(withConstant: false);
            indexedRoot = CreateStoreKernelRoot(withConstant: true);
            writer.WriteLine($"[store-kernel-precompile] total={files.Length}; workers={ShaderCompilerWorkers}; normalized host ABI only");

            Parallel.ForEach(files, new ParallelOptions
            {
                MaxDegreeOfParallelism = ShaderCompilerWorkers,
                CancellationToken = cancellation.Token
            }, file =>
            {
                var identity = Path.GetFileNameWithoutExtension(file);
                var digest = "-";
                var layout = "-";
                var status = "unsupported";
                var hit = false;

                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!IsCanonicalStoreIdentity(identity))
                    {
                        throw new InvalidDataException(message: "Expected an uppercase SHA-256 capture filename.");
                    }

                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var length = input.Length;

                    if (length < 32 || length > NativeBufferStoreCompiler.MaximumContainerBytes)
                    {
                        // Large captured containers are outside this bounded translator family.
                        status = "outside-store-translator-bounds";
                        Interlocked.Increment(ref unsupported);
                    }
                    else
                    {
                        var bytes = new byte[(int)length];
                        input.ReadExactly(bytes);
                        var actual = Convert.ToHexString(SHA256.HashData(bytes));

                        if (!string.Equals(actual, identity, StringComparison.Ordinal))
                        {
                            identity = actual;
                            status = "identity-mismatch";
                            Interlocked.Increment(ref invalid);
                        }
                        else if (NativeBufferStoreCompiler.Translate(container: bytes) is not { } plan
                            || !NativeStoreKernelCompiler.TryLower(plan: plan, kernel: out var kernel))
                        {
                            Interlocked.Increment(ref unsupported);
                        }
                        else
                        {
                            Interlocked.Increment(ref admitted);
                            layout = kernel.Layout.ToString();
                            digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(kernel.Source)));
                            var result = kernels.GetOrAdd(digest, _ => new Lazy<NativeStoreKernelResult>(() =>
                                TryCompileNativeStoreKernel(kernel, kernel.RequiresConstant ? indexedRoot : scalarRoot, writer),
                                LazyThreadSafetyMode.ExecutionAndPublication)).Value;
                            status = result.Status;
                            hit = result.CacheHit;

                            if (result.Status == "normalized-pso-ready")
                            {
                                Interlocked.Increment(ref ready);
                            }
                            else
                            {
                                Interlocked.Increment(ref failed);
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                    or InvalidDataException or NotSupportedException or OverflowException)
                {
                    if (!IsCanonicalStoreIdentity(identity))
                    {
                        identity = "-";
                    }

                    status = "failed:" + ex.GetType().Name;
                    Interlocked.Increment(ref failed);
                }

                lock (gate)
                {
                    report.WriteLine($"{identity}\t{digest}\t{layout}\t{status}\t{hit}");
                    processed++;

                    if ((processed & 255) == 0 || processed == files.Length)
                    {
                        report.Flush();
                        writer.WriteLine($"[store-kernel-precompile] {processed}/{files.Length}; admitted={Volatile.Read(ref admitted)}; normalized-pso-ready={Volatile.Read(ref ready)}; unsupported={Volatile.Read(ref unsupported)}; invalid={Volatile.Read(ref invalid)}; failed={Volatile.Read(ref failed)}");
                    }
                }
            });

            var distinctReady = 0;
            var distinctHits = 0;

            foreach (var result in kernels.Values)
            {
                if (result.Value.Status != "normalized-pso-ready")
                {
                    continue;
                }

                distinctReady++;

                if (result.Value.CacheHit)
                {
                    distinctHits++;
                }
            }

            report.Flush();
            writer.WriteLine($"[store-kernel-precompile] processed={processed}; admitted={admitted}; normalized-pso-ready-containers={ready}; distinct-native-kernels={distinctReady}; distinct-cache-hits={distinctHits}; unsupported={unsupported}; invalid={invalid}; failed={failed}; guest-pso-ready=not-measured; GPU-executed=not-measured");
            return admitted > 0 && invalid == 0 && failed == 0 && ready == admitted ? 0 : 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            writer.WriteLine("Store kernel compilation cancelled; completed artifacts remain available.");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            ReleaseHostObject(value: indexedRoot);
            ReleaseHostObject(value: scalarRoot);
        }
    }

    private static bool IsCanonicalStoreIdentity(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (var c in value)
        {
            if (c is not (>= '0' and <= '9' or >= 'A' and <= 'F'))
            {
                return false;
            }
        }

        return true;
    }

    private readonly record struct NativeStoreKernelResult(string Status, bool CacheHit);

    private static NativeStoreKernelResult TryCompileNativeStoreKernel(
        NativeStoreKernel kernel,
        nint root,
        TextWriter report)
    {
        try
        {
            return CompileNativeStoreKernel(kernel, root, report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidDataException or NotSupportedException or OverflowException)
        {
            return new NativeStoreKernelResult("failed:" + ex.GetType().Name, false);
        }
    }

    private static NativeStoreKernelResult CompileNativeStoreKernel(
        NativeStoreKernel kernel,
        nint root,
        TextWriter report)
    {
        var bytecode = CompilePersistentShader(source: kernel.Source, profile: "cs_5_1", report: report, requirePersistence: true);

        if (bytecode is null)
        {
            return new NativeStoreKernelResult("bytecode-refused", false);
        }

        void* pipeline = null;
        var pipelineId = PipelineId;

        try
        {
            fixed (byte* code = bytecode)
            {
                var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE
                    {
                        pShaderBytecode = code,
                        BytecodeLength = (nuint)bytecode.Length
                    }
                };

                var hr = CreateCachedWorkbenchComputePipeline(description: &desc, iid: &pipelineId,
                    pipeline: &pipeline, hit: out var hit);

                return new NativeStoreKernelResult(
                    hr >= 0 && pipeline != null ? "normalized-pso-ready" : $"driver-refused:0x{hr:X8}", hit);
            }
        }
        finally
        {
            ReleaseHostObject(value: (nint)pipeline);
        }
    }

    private static nint CreateStoreKernelRoot(bool withConstant)
    {
        var range = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV,
            NumDescriptors = 1,
            BaseShaderRegister = 0,
            RegisterSpace = 0,
            OffsetInDescriptorsFromTableStart = 0
        };

        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];
        new Span<D3D12_ROOT_PARAMETER1>(parameters, 2).Clear();
        parameters[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        parameters[0].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        if (withConstant)
        {
            parameters[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
            parameters[1].Anonymous.Constants = new D3D12_ROOT_CONSTANTS
            {
                ShaderRegister = 0,
                RegisterSpace = 0,
                Num32BitValues = 1
            };
        }

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
        {
            Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1
        };
        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = withConstant ? 2U : 1U,
            pParameters = parameters
        };

        nint blob = 0, errors = 0;
        void* root = null;
        var rootId = new Guid("c54a6b66-72df-4ee8-8be5-a946a1429214");

        try
        {
            CheckHostResult(resultCode: SerializeWorkbenchRoot(description: &description, blob: &blob, errors: &errors),
                operation: "normalized store root serialization");
            RequireHostObject(value: blob, name: "normalized store root blob");
            var bytes = ReadShaderBlob(blob: blob, limit: MaximumRootSignatureBytes);

            fixed (byte* data = bytes)
            {
                CheckHostResult(resultCode: CreateWorkbenchRootSignature(nodes: 0, data: data, size: (nuint)bytes.Length,
                    iid: &rootId, root: &root), operation: "normalized store root creation");
            }

            RequireHostObject(value: (nint)root, name: "normalized store root");
            var result = (nint)root;
            root = null;
            return result;
        }
        finally
        {
            ReleaseHostObject(value: (nint)root);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }
}
