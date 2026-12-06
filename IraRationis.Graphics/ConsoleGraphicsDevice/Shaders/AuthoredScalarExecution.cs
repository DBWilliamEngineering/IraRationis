// /*
//  * @file AuthoredScalarExecution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\AuthoredScalarExecution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Media;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Scalar;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int AuthoredScalarBytes = ScalarReferenceExecutor.StateWords * sizeof(uint);

    private const int AuthoredScalarInputA = 256;

    private const int AuthoredScalarInputB = AuthoredScalarInputA + AuthoredScalarBytes;

    private const int AuthoredScalarZero = AuthoredScalarInputB + AuthoredScalarBytes;

    private const int AuthoredScalarUploadBytes = AuthoredScalarZero + AuthoredScalarBytes;

    private const int AuthoredScalarDispatches = 3;

    /// <summary>
    ///     Original scalar fixture executed through the runtime-owned D3D12 device and
    ///     media queue. No guest descriptors, memory addresses or title assets are accepted.
    /// </summary>
    public static void VerifyAuthoredScalarBatch(
        MediaGpuContext context)
    {
        ArgumentNullException.ThrowIfNull(argument: context);

        ScalarValueGraphProbe.Verify();

        var started = Stopwatch.GetTimestamp();

        // Original fixture: dynamic add/subtract and bitwise operations, repeated
        // expressions, overwritten values, then the existing known constant results.
        uint[] words =
        [
            0x80058104, 0x80068104, 0x80878104, 0x87080405, 0x88090405, 0x890a0405,
            0xbe8b0385, 0xbe8b0386, 0xbe800385, 0x80018100, 0xb002fffe,
            0x8003ff01, 0x12345678, 0x800c810c, 0xbf810000
        ];

        var code = new byte[words.Length * sizeof(uint)];

        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: code.AsSpan(start: index * sizeof(uint)),
                value: words[index]);
        }

        var inputA = new uint[ScalarReferenceExecutor.StateWords];
        var inputB = new uint[ScalarReferenceExecutor.StateWords];

        inputA[4] = 0x11223344;
        inputB[4] = 0x55667788;
        inputA[ScalarReferenceExecutor.RegisterCount] = 1;
        inputB[12] = uint.MaxValue;

        var expectedA = ScalarReferenceExecutor.Execute(
            code: code,
            initial: inputA);

        var expectedB = ScalarReferenceExecutor.Execute(
            code: code,
            initial: inputB);

        if (expectedA[0] != 5
            || expectedA[1] != 6
            || expectedA[2] != 0xfffffffe
            || expectedA[3] != 0x1234567e
            || expectedA[4] != inputA[4]
            || expectedB[4] != inputB[4]
            || expectedA[12] != 1
            || expectedB[12] != 0
            || expectedA[ScalarReferenceExecutor.RegisterCount] != 0
            || expectedB[ScalarReferenceExecutor.RegisterCount] != 1)
        {
            throw new InvalidOperationException(
                message: "Authored scalar reference result differs from known constants.");
        }

        var graph = ScalarValueGraph.Build(code: code);

        if (!graph
                .Evaluate(initial: inputA)
                .AsSpan()
                .SequenceEqual(other: expectedA)
            || !graph
                .Evaluate(initial: inputB)
                .AsSpan()
                .SequenceEqual(other: expectedB))
        {
            throw new InvalidOperationException(message: "R65 optimized scalar graph differs from CPU reference.");
        }

        var source = graph.EmitTypedCompute();

        Console.WriteLine(
            value:
            $"[runtime] IRX-R65: values={graph.ValueCount}; live={graph.LiveValueCount}; eliminated={graph.ValueCount - graph.LiveValueCount}; sourceChars={source.Length}; backend=typed-hlsl.");

        var lowered = Stopwatch.GetTimestamp();

        context.AcquireDeviceQueue(
            device: out var device,
            queue: out var queue);

        try
        {
            if (device != (nint)_host || queue == 0)
            {
                throw new InvalidOperationException(
                    message: "Authored scalar execution requires the runtime host device.");
            }

            ExecuteAuthoredScalarBatch(
                queue: queue,
                source: source,
                inputA: inputA,
                inputB: inputB,
                expectedA: expectedA,
                expectedB: expectedB,
                started: started,
                lowered: lowered);

            if (Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_TYPED_COMPUTE") == "1")
            {
                VerifyAuthoredTypedCompute(queue: queue);
            }
        }
        finally
        {
            ReleaseHostObject(value: queue);
            ReleaseHostObject(value: device);
        }
    }

    private static void VerifyAuthoredTypedCompute(
        nint queue)
    {
        var started = Stopwatch.GetTimestamp();
        var program = TypedComputeProbe.CreateProgram();

        TypedComputeProbe.Verify(program: program);

        var inputA = TypedComputeProbe.CreateInput(iterations: 3);
        var inputB = TypedComputeProbe.CreateInput(iterations: 100);
        var expectedA = TypedComputeProbe.Expected(iterations: 3);
        var expectedB = TypedComputeProbe.Expected(iterations: 100);
        var source = program.EmitHlsl();
        var lowered = Stopwatch.GetTimestamp();

        ExecuteAuthoredScalarBatch(
            queue: queue,
            source: source,
            inputA: inputA,
            inputB: inputB,
            expectedA: expectedA,
            expectedB: expectedB,
            started: started,
            lowered: lowered,
            reportMarker: "IRX-R66-GPU");

        Console.WriteLine(
            value:
            "[runtime] IRX-R66: returned=2; exhausted=1; outputWords=309; partialOutput=none; readback=verified.");
    }

    private static void ExecuteAuthoredScalarBatch(
        nint queue,
        string source,
        ReadOnlySpan<uint> inputA,
        ReadOnlySpan<uint> inputB,
        ReadOnlySpan<uint> expectedA,
        ReadOnlySpan<uint> expectedB,
        long started,
        long lowered,
        string reportMarker = "IRX-R58-62")
    {
        if (sizeof(BufferShaderResourceView) != sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC)
            || sizeof(BufferUnorderedAccessView) != sizeof(D3D12_UNORDERED_ACCESS_VIEW_DESC))
        {
            throw new InvalidOperationException(message: "Authored scalar host descriptor ABI mismatch.");
        }

        nint root = 0, pipeline = 0, output = 0, readback = 0;

        try
        {
            CreateDescriptorComputePipeline(
                root: out root,
                pipeline: out pipeline,
                source: source);

            var compiled = Stopwatch.GetTimestamp();
            var description = HostBufferDescription(bytes: AuthoredScalarBytes);

            description.Flags = 4;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &output),
                operation: "Authored scalar UAV");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: AuthoredScalarDispatches * AuthoredScalarBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "Authored scalar readback");

            RequireHostObject(
                value: output,
                name: "Authored scalar UAV");

            RequireHostObject(
                value: readback,
                name: "Authored scalar readback");

            using var utility = AcquireUtilityContext(
                uploadBytes: AuthoredScalarUploadBytes,
                descriptorCount: 2 * DescriptorTableCache.DescriptorsPerTable,
                versioned: true);

            var data = new byte[AuthoredScalarUploadBytes];

            MemoryMarshal
                .AsBytes(span: inputA)
                .CopyTo(
                    destination: data.AsSpan(
                        start: AuthoredScalarInputA,
                        length: AuthoredScalarBytes));

            MemoryMarshal
                .AsBytes(span: inputB)
                .CopyTo(
                    destination: data.AsSpan(
                        start: AuthoredScalarInputB,
                        length: AuthoredScalarBytes));

            utility.PrepareVersionedUpload(data: data);

            var catalog = new DescriptorBindingCatalog(capacity: 2);

            var uploadIdentity = catalog.Register(
                id: 1,
                length: AuthoredScalarUploadBytes,
                writable: false);

            var outputIdentity = catalog.Register(
                id: 2,
                length: AuthoredScalarBytes,
                writable: true);

            var cache = new DescriptorTableCache(
                catalog: catalog,
                capacity: 2);

            var tableA = new ComputeBufferTable(
                Constant: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.Constant,
                    Offset: 0,
                    Length: 256),
                Input: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.ShaderResource,
                    Offset: AuthoredScalarInputA,
                    Length: AuthoredScalarBytes),
                Output: new BufferDescriptor(
                    Resource: outputIdentity,
                    Kind: BufferViewKind.UnorderedAccess,
                    Offset: 0,
                    Length: AuthoredScalarBytes));

            var tableB = tableA with { Input = tableA.Input with { Offset = AuthoredScalarInputB } };

            var leaseA = cache.TryAcquire(table: tableA)
                ?? throw new InvalidOperationException(message: "Scalar table A unavailable.");

            var leaseB = cache.TryAcquire(table: tableB)
                ?? throw new InvalidOperationException(message: "Scalar table B unavailable.");

            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var gpu = heap->GetGPUDescriptorHandleForHeapStart();
            var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
            {
                throw new InvalidOperationException(message: "Invalid authored scalar descriptor handles.");
            }

            var gpuA = BindAuthoredScalarTable(
                cache: cache,
                lease: leaseA,
                cpu: cpu,
                gpu: gpu,
                increment: increment,
                upload: utility.Upload,
                output: output);

            var gpuB = BindAuthoredScalarTable(
                cache: cache,
                lease: leaseB,
                cpu: cpu,
                gpu: gpu,
                increment: increment,
                upload: utility.Upload,
                output: output);

            var list = (ID3D12GraphicsCommandList*)utility.List;

            list->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);

            list->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
            list->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            for (var index = 0; index < AuthoredScalarDispatches; index++)
            {
                // Clear output before each dispatch; read back every result separately.
                // Explicit transitions order UAV writes against the copy operations.
                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: 0,
                    after: CopyDestination);

                list->CopyBufferRegion(
                    pDstBuffer: (ID3D12Resource*)output,
                    DstOffset: 0,
                    pSrcBuffer: (ID3D12Resource*)utility.Upload,
                    SrcOffset: AuthoredScalarZero,
                    NumBytes: AuthoredScalarBytes);

                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: CopyDestination,
                    after: 8);

                list->SetComputeRootDescriptorTable(
                    RootParameterIndex: 0,
                    BaseDescriptor: index == 1
                        ? gpuB
                        : gpuA);

                list->Dispatch(
                    ThreadGroupCountX: 1,
                    ThreadGroupCountY: 1,
                    ThreadGroupCountZ: 1);

                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: 8,
                    after: CopySource);

                list->CopyBufferRegion(
                    pDstBuffer: (ID3D12Resource*)readback,
                    DstOffset: (ulong)(index * AuthoredScalarBytes),
                    pSrcBuffer: (ID3D12Resource*)output,
                    SrcOffset: 0,
                    NumBytes: AuthoredScalarBytes);

                TransitionHostResource(
                    list: utility.List,
                    resource: output,
                    before: CopySource,
                    after: 0);
            }

            // Private logical table ordinals, both covered by ONE real completion.
            // Nothing can reclaim or overwrite a table before the completion wait.
            cache.MarkSubmitted(
                lease: leaseA,
                fence: 1);

            cache.MarkSubmitted(
                lease: leaseB,
                fence: 2);

            var recorded = Stopwatch.GetTimestamp();

            utility.SubmitAndWait(queue: queue);

            var completed = Stopwatch.GetTimestamp();

            cache.Collect(completedFence: 2);
            cache.EnsureIdle();
            catalog.Remove(identity: uploadIdentity);
            catalog.Remove(identity: outputIdentity);

            VerifyAuthoredScalarReadback(
                readback: readback,
                expectedA: expectedA,
                expectedB: expectedB);

            if (cache.Materializations != 2 || cache.Misses != 2 || cache.Backpressure != 0)
            {
                throw new InvalidOperationException(message: "Authored scalar descriptor accounting mismatch.");
            }

            Console.WriteLine(
                value: FormattableString.Invariant(
                    formattable:
                    $"[runtime] {reportMarker}: scalarDispatches={AuthoredScalarDispatches}; tableMaterializations={cache.Materializations}; submissions=1; completionWaits=1; uploadBytes={utility.LastUploadBytes}; loweringMs={Stopwatch.GetElapsedTime(startingTimestamp: started, endingTimestamp: lowered).TotalMilliseconds:F3}; compileAndAcquireMs={Stopwatch.GetElapsedTime(startingTimestamp: lowered, endingTimestamp: compiled).TotalMilliseconds:F3}; recordMs={Stopwatch.GetElapsedTime(startingTimestamp: compiled, endingTimestamp: recorded).TotalMilliseconds:F3}; completionMs={Stopwatch.GetElapsedTime(startingTimestamp: recorded, endingTimestamp: completed).TotalMilliseconds:F3}; readback=verified."));
        }
        finally
        {
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: root);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: output);
        }
    }

    private static D3D12_GPU_DESCRIPTOR_HANDLE BindAuthoredScalarTable(
        DescriptorTableCache cache,
        DescriptorTableCacheLease lease,
        D3D12_CPU_DESCRIPTOR_HANDLE cpu,
        D3D12_GPU_DESCRIPTOR_HANDLE gpu,
        uint increment,
        nint upload,
        nint output)
    {
        var offset = checked((ulong)lease.DescriptorOffset * increment);

        cpu.ptr = checked(cpu.ptr + (nuint)offset);
        gpu.ptr = checked(gpu.ptr + offset);

        if (!lease.RequiresMaterialization)
        {
            return gpu;
        }

        MaterializeTable(
            cpu: cpu,
            increment: increment,
            upload: upload,
            output: output,
            table: lease.Table);

        cache.MarkMaterialized(lease: lease);

        return gpu;
    }

    private static void VerifyAuthoredScalarReadback(
        nint readback,
        ReadOnlySpan<uint> expectedA,
        ReadOnlySpan<uint> expectedB)
    {
        var range = new HostRange { End = AuthoredScalarDispatches * AuthoredScalarBytes };
        var noWrite = default(HostRange);
        void* mapped = null;

        var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
            value: readback,
            index: 8);

        var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
            value: readback,
            index: 9);

        CheckHostResult(
            resultCode: map(
                readback,
                0,
                &range,
                &mapped),
            operation: "Authored scalar readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "Authored scalar readback is null.");
            }

            var results = new ReadOnlySpan<uint>(
                pointer: mapped,
                length: AuthoredScalarDispatches * ScalarReferenceExecutor.StateWords);

            for (var index = 0; index < AuthoredScalarDispatches; index++)
            {
                var expected = index == 1
                    ? expectedB
                    : expectedA;

                var actual = results.Slice(
                    start: index * ScalarReferenceExecutor.StateWords,
                    length: ScalarReferenceExecutor.StateWords);

                if (!actual.SequenceEqual(other: expected))
                {
                    throw new InvalidOperationException(
                        message: $"Authored scalar dispatch {index} differs from CPU reference.");
                }
            }
        }
        finally
        {
            unmap(
                readback,
                0,
                &noWrite);
        }
    }
}
