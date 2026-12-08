using System.Buffers;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // This is a real, write-only GPU backend for the proved guest store family.
    // CPU-authoritative resources require readback before publication. It does not
    // imply general GPU residency or arbitrary guest shader support.
    private static readonly bool GuestStoreGpuEnabled =
        Environment.GetEnvironmentVariable("IRX_GUEST_STORE_GPU") == "1";

    private const int GuestStorePipelineCapacity = 64;
    private static readonly Dictionary<NativeStoreKernel, LinkedListNode<GuestStorePipeline>> GuestStorePipelines = new();
    private static readonly LinkedList<GuestStorePipeline> GuestStoreRecency = new();
    private static long _guestStoreGpuCompleted;
    private static long _guestStoreGpuUnavailable;

    private sealed record GuestStorePipeline(NativeStoreKernel Kernel, nint Root, nint Pipeline);
    private sealed record GuestStoreReadback(NativeStoreDispatch Dispatch, uint[] Words);

    // The same compiler and host ABI are used during offline shader preparation,
    // captured guest PSO materialization, and live guest dispatch acquisition.
    private static byte[]? CompileGuestStoreBytecode(NativeStoreKernel kernel, TextWriter report, bool requirePersistence)
    {
        EnsureShaderWorkbench();
        var compiler = Environment.GetEnvironmentVariable("IRX_TRUSTED_DXC_PATH");
        if (string.IsNullOrWhiteSpace(compiler))
        {
            return CompilePersistentShader(kernel.Source, "cs_5_1", report, requirePersistence);
        }
        var temporary = Directory.CreateTempSubdirectory("irx-guest-store-");
        try
        {
            var source = Path.Combine(temporary.FullName, "stage.hlsl");
            var output = Path.Combine(temporary.FullName, "stage.dxil");
            File.WriteAllText(source, kernel.Source);
            return TrustedDxcCompiler.Compile(compiler, source, "cs_6_5",
                WorkbenchCacheDirectory(layer: "guest-store-dxil-v1"), output) == 0
                ? File.ReadAllBytes(output) : null;
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    // All callers hold HostResourceGate until the returned PSO is no longer used.
    // Eviction releases only completed utility work; no pointer escapes to a guest.
    private static GuestStorePipeline? AcquireGuestStorePipeline(NativeStoreKernel kernel, TextWriter report)
    {
        if (GuestStorePipelines.TryGetValue(kernel, out var cached))
        {
            GuestStoreRecency.Remove(cached);
            GuestStoreRecency.AddFirst(cached);
            return cached.Value;
        }
        var bytecode = CompileGuestStoreBytecode(kernel, report, requirePersistence: false);
        if (bytecode is null)
        {
            return null;
        }
        nint root = 0;
        void* pipeline = null;
        try
        {
            root = CreateStoreKernelRoot(kernel.RequiresConstant);
            var iid = PipelineId;
            fixed (byte* code = bytecode)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = code, BytecodeLength = (nuint)bytecode.Length }
                };
                if (CreateCachedWorkbenchComputePipeline(&description, &iid, &pipeline, out var _) < 0 || pipeline == null)
                {
                    return null;
                }
            }
            var entry = new GuestStorePipeline(kernel, root, (nint)pipeline);
            var node = new LinkedListNode<GuestStorePipeline>(entry);
            GuestStorePipelines.Add(kernel, node);
            GuestStoreRecency.AddFirst(node);
            root = 0;
            pipeline = null;
            if (GuestStorePipelines.Count > GuestStorePipelineCapacity)
            {
                var victim = GuestStoreRecency.Last!;
                GuestStoreRecency.RemoveLast();
                _ = GuestStorePipelines.Remove(victim.Value.Kernel);
                ReleaseHostObject(victim.Value.Pipeline);
                ReleaseHostObject(victim.Value.Root);
            }
            return entry;
        }
        finally
        {
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject(root);
        }
    }

    public static string PrepareGuestStorePipeline(byte[] shader, byte[] root, TextWriter report)
    {
        if (!GuestStoreGpuEnabled || NativeBufferStoreCompiler.Translate(shader) is not { } plan
            || !NativeStoreKernelCompiler.TryLower(plan, out var kernel))
        {
            return "not-admitted";
        }
        if (!MatchesBufferStoreRoot(plan, root))
        {
            return "root-refused";
        }
        if ((_host == null && InitializeHost() < 0) || _host == null)
        {
            return "host-unavailable";
        }
        lock (HostResourceGate)
        {
            try
            {
                return AcquireGuestStorePipeline(kernel, report) is not null ? "native-ready" : "driver-or-compiler-refused";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or InvalidDataException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                report.WriteLine($"[guest-store-materialize] preparation refused: {exception.Message}");
                return "driver-or-compiler-refused";
            }
        }
    }

    private static GuestStoreReadback? TryExecuteGuestStoreGpu(nint queue, NativeBufferStoreBoundary operation)
    {
        if (!GuestStoreGpuEnabled || !operation.GpuCandidate
            || !NativeStoreDispatch.TryCreate(operation.Plan, operation.GroupsX, operation.InlineScalar,
                operation.WordCount, out var dispatch) || dispatch is null)
        {
            return null;
        }
        // DIRECT utility lists may not be submitted to a native COMPUTE queue.
        // The recording's native queue kind is independently checked here.
        if (((ID3D12CommandQueue*)queue)->GetDesc().Type != D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT)
        {
            return null;
        }
        GuestStorePipeline? pipeline;
        try
        {
            pipeline = AcquireGuestStorePipeline(dispatch.Kernel, Console.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            // Nothing has been submitted. The old proved CPU implementation remains
            // available if host compilation or root creation was refused.
            Console.Error.WriteLine($"[graphics] IRX-GUEST-STORE-GPU preparation refused: {exception.Message}");
            pipeline = null;
        }
        if (pipeline is null)
        {
            var count = Interlocked.Increment(ref _guestStoreGpuUnavailable);
            if (count <= 8 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine($"[graphics] IRX-GUEST-STORE-GPU: compiler/device refused; cpu-fallback={count}.");
            }
            return null;
        }
        return RunGuestStoreGpu(queue, pipeline, dispatch);
    }

    private static GuestStoreReadback RunGuestStoreGpu(nint queue, GuestStorePipeline pipeline, NativeStoreDispatch dispatch)
    {
        var words = new uint[dispatch.StagingWords];
        dispatch.InitializePoison(words);
        var bytes = checked((ulong)words.Length * sizeof(uint));
        nint output = 0, readback = 0;
        try
        {
            var description = HostBufferDescription(bytes);
            description.Flags = 4;
            CheckHostResult(CreateHostResource(description, 1, 0, &output), "guest store GPU output");
            RequireHostObject(output, "guest store GPU output");
            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), 3, CopyDestination, &readback), "guest store readback");
            RequireHostObject(readback, "guest store readback");
            using var utility = AcquireUtilityContext(bytes, 1, versioned: true);
            utility.PrepareVersionedUpload(MemoryMarshal.AsBytes(words.AsSpan()));
            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var gpu = heap->GetGPUDescriptorHandleForHeapStart();
            if (cpu.ptr == 0 || gpu.ptr == 0)
            {
                throw new InvalidOperationException("Guest store descriptor heap has no usable handles.");
            }
            var typed = dispatch.Kernel.Layout is NativeStoreKernelLayout.TypedScalar or NativeStoreKernelLayout.TypedIndexed;
            var structured = dispatch.StructureStride != 0;
            var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = typed ? DXGI_FORMAT.DXGI_FORMAT_R32_UINT : structured
                    ? DXGI_FORMAT.DXGI_FORMAT_UNKNOWN : DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            };
            view.Anonymous.Buffer.NumElements = (uint)(structured ? words.Length / dispatch.StructureStride : words.Length);
            view.Anonymous.Buffer.StructureByteStride = (uint)(dispatch.StructureStride * sizeof(uint));
            view.Anonymous.Buffer.Flags = typed || structured ? 0 : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;
            _host->CreateUnorderedAccessView((ID3D12Resource*)output, null, &view, cpu);
            var list = (ID3D12GraphicsCommandList*)utility.List;
            TransitionHostResource(utility.List, output, 0, CopyDestination);
            list->CopyBufferRegion((ID3D12Resource*)output, 0, (ID3D12Resource*)utility.Upload, 0, bytes);
            TransitionHostResource(utility.List, output, CopyDestination, 8);
            list->SetDescriptorHeaps(1, &heap);
            list->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            list->SetComputeRootSignature((ID3D12RootSignature*)pipeline.Root);
            list->SetComputeRootDescriptorTable(0, gpu);
            if (dispatch.Kernel.RequiresConstant)
            {
                list->SetComputeRoot32BitConstant(1, dispatch.Argument, 0);
            }
            list->Dispatch(dispatch.Groups, 1, 1);
            TransitionHostResource(utility.List, output, 8, CopySource);
            list->CopyBufferRegion((ID3D12Resource*)readback, 0, (ID3D12Resource*)output, 0, bytes);
            // UtilityContext fails fast on unproved completion. Never release an
            // in-flight resource or publish an unfinished GPU result to guest memory.
            utility.SubmitAndWait(queue);
            var range = new HostRange { End = (nuint)bytes };
            var noWrite = default(HostRange);
            void* mapped = null;
            var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(readback, 8);
            var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(readback, 9);
            CheckHostResult(map(readback, 0, &range, &mapped), "guest store readback map");
            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("Guest store readback mapped null.");
                }
                new ReadOnlySpan<uint>(mapped, words.Length).CopyTo(words);
            }
            finally
            {
                unmap(readback, 0, &noWrite);
            }
            if (!dispatch.VerifyReadback(words))
            {
                throw new InvalidOperationException("Guest store GPU results differ from proved native store effects.");
            }
            return new GuestStoreReadback(dispatch, words);
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(output);
        }
    }

    private static void PublishGuestStoreGpu(in CpuBufferView view, GuestStoreReadback result)
    {
        var dispatch = result.Dispatch;
        var effect = 0;
        if (!dispatch.TryNextRun(ref effect, out var first, out var count))
        {
            throw new InvalidOperationException("Verified GPU store has no publication effects.");
        }
        // Keep the contiguous fast path. Sparse output on an owned CPU backing
        // can publish the actual GPU words with one guarded native masked copy.
        var published = false;
        if (effect < dispatch.EffectCount && CanUseBatchBufferPublication()
            && HasStableOwnedBufferPublication(view))
        {
            var rented = ArrayPool<ulong>.Shared.Rent(dispatch.PublicationMaskWords);
            try
            {
                var mask = rented.AsSpan(0, dispatch.PublicationMaskWords);
                dispatch.FillPublicationMask(mask);
                published = TryPublishOwnedBufferMask(view, result.Words.AsSpan(0, dispatch.WrittenExtent), mask);
            }
            finally
            {
                ArrayPool<ulong>.Shared.Return(rented);
            }
        }
        if (!published)
        {
            do
            {
                WriteGuestBufferWords(view.Address + (ulong)first * sizeof(uint), result.Words.AsSpan(first, count));
            }
            while (dispatch.TryNextRun(ref effect, out first, out count));
        }
        var completed = Interlocked.Increment(ref _guestStoreGpuCompleted);
        if (completed <= 8 || (completed & (completed - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-GUEST-STORE-GPU COMPLETED: dispatches={completed}; layout={result.Dispatch.Kernel.Layout}; words={result.Dispatch.WrittenExtent}; GPU-readback=True; guest-publication=True.");
        }
    }
}
