// /*
//  * @file DescriptorBindingProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Descriptors\DescriptorBindingProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int DescriptorProbeUploadBytes = 560;

    private const int DescriptorProbeOutputBytes = 16;

    private const uint UnorderedAccessResourceFlag = 8;

    // Original authored fixture. No guest shader, descriptor or memory translation.
    private const string DescriptorProbeShader = """
                                                 cbuffer Parameters : register(b0)
                                                 {
                                                     uint Addend;
                                                 };
                                                 Buffer<uint> Input : register(t0);
                                                 RWBuffer<uint> Output : register(u0);

                                                 [numthreads(4, 1, 1)]
                                                 void main(uint3 id : SV_DispatchThreadID)
                                                 {
                                                     Output[id.x] = Input[id.x] + Addend;
                                                 }
                                                 """;

    internal static void VerifyDescriptorTables(
        nint guestQueue)
    {
        var queue = Host(value: guestQueue);

        if (_host == null || queue == 0)
        {
            throw new InvalidOperationException(message: "R52 requires an initialized host device and direct queue.");
        }

        if (sizeof(BufferShaderResourceView) != sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC)
            || sizeof(BufferUnorderedAccessView) != sizeof(D3D12_UNORDERED_ACCESS_VIEW_DESC))
        {
            throw new InvalidOperationException(message: "R52 host descriptor ABI size mismatch.");
        }

        var output = nint.Zero;
        var readback = nint.Zero;
        var root = nint.Zero;
        var pipeline = nint.Zero;

        try
        {
            using var utility = AcquireUtilityContext(
                uploadBytes: DescriptorProbeUploadBytes,
                descriptorCount: 2 * DescriptorTableCache.DescriptorsPerTable,
                versioned: true);

            var input = CreateDescriptorProbeUploadData();

            var outputDescription = HostBufferDescription(bytes: DescriptorProbeOutputBytes);

            outputDescription.Flags = 4;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: outputDescription,
                    heapKind: 1,
                    state: 0,
                    output: &output),
                operation: "R52 UAV allocation");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: DescriptorProbeOutputBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "R52 readback allocation");

            RequireHostObject(
                value: output,
                name: "R52 output");

            RequireHostObject(
                value: readback,
                name: "R52 readback");

            CreateDescriptorComputePipeline(
                root: out root,
                pipeline: out pipeline);

            var catalog = new DescriptorBindingCatalog(capacity: 2);

            var uploadIdentity = catalog.Register(
                id: 1,
                length: DescriptorProbeUploadBytes,
                writable: false);

            var outputIdentity = catalog.Register(
                id: 2,
                length: DescriptorProbeOutputBytes,
                writable: true);

            var cache = new DescriptorTableCache(
                catalog: catalog,
                capacity: 2);

            var first = new ComputeBufferTable(
                Constant: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.Constant,
                    Offset: 0,
                    Length: 256),
                Input: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.ShaderResource,
                    Offset: 512,
                    Length: 16),
                Output: new BufferDescriptor(
                    Resource: outputIdentity,
                    Kind: BufferViewKind.UnorderedAccess,
                    Offset: 0,
                    Length: 16));

            var second = first with
            {
                Constant = first.Constant with { Offset = 256 },
                Input = first.Input with { Offset = 528 }
            };

            // Each ordinal is published only after the actual host fence wait succeeds.
            // These are private serial probe ordinals, not the host fence's native values.
            ExecuteDescriptorTableProbe(
                queue: queue,
                utility: utility,
                root: root,
                pipeline: pipeline,
                output: output,
                readback: readback,
                cache: cache,
                table: first,
                ordinal: 1,
                input: input,
                expected: [9, 11, 13, 15]);

            var initialBytes = utility.LastUploadBytes;

            utility.Reset();

            MemoryMarshal
                .Cast<byte, uint>(span: input.AsSpan())[index: 0] = 8;

            ExecuteDescriptorTableProbe(
                queue: queue,
                utility: utility,
                root: root,
                pipeline: pipeline,
                output: output,
                readback: readback,
                cache: cache,
                table: first,
                ordinal: 2,
                input: input,
                expected: [10, 12, 14, 16]);

            var changedBytes = utility.LastUploadBytes;

            utility.Reset();

            MemoryMarshal
                .Cast<byte, uint>(span: input.AsSpan())[index: 0] = 7;

            ExecuteDescriptorTableProbe(
                queue: queue,
                utility: utility,
                root: root,
                pipeline: pipeline,
                output: output,
                readback: readback,
                cache: cache,
                table: second,
                ordinal: 3,
                input: input,
                expected: [29, 39, 49, 59]);

            var restoredBytes = utility.LastUploadBytes;

            utility.Reset();

            ExecuteDescriptorTableProbe(
                queue: queue,
                utility: utility,
                root: root,
                pipeline: pipeline,
                output: output,
                readback: readback,
                cache: cache,
                table: first,
                ordinal: 4,
                input: input,
                expected: [9, 11, 13, 15]);

            if (initialBytes is not (0 or DescriptorProbeUploadBytes)
                || changedBytes != 256
                || restoredBytes != 256
                || utility.LastUploadBytes != 0)
            {
                throw new InvalidOperationException(message: "R53 versioned utility upload accounting mismatch.");
            }

            Console.WriteLine(
                value: $"[graphics-probe] IRX-R53: initialBytes={initialBytes}; changedBytes={changedBytes}; "
                + $"restoredBytes={restoredBytes}; unchangedBytes={utility.LastUploadBytes}; readback=verified.");

            cache.EnsureIdle();

            catalog.Remove(identity: uploadIdentity);
            catalog.Remove(identity: outputIdentity);

            if (cache.Hits != 2 || cache.Misses != 2 || cache.Materializations != 2 || cache.Backpressure != 0)
            {
                throw new InvalidOperationException(
                    message: "R52 descriptor cache accounting differs from the fixture.");
            }

            Console.WriteLine(
                value: $"[graphics-probe] IRX-R52: dispatches=4; tableHits={cache.Hits}; "
                + $"tableMisses={cache.Misses}; materializations={cache.Materializations}; "
                + "nativeDescriptors=6; heapCount=1; readback=verified.");
        }
        finally
        {
            ReleaseHostObject(value: pipeline);
            ReleaseHostObject(value: root);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: output);
        }

        VerifyLogicalVccGpu(queue: queue);
        VerifyNativeIntegerLaneGpu(queue: queue);
        VerifyNativeRasterLaneGpu();
    }

    private static byte[] CreateDescriptorProbeUploadData()
    {
        var data = new byte[DescriptorProbeUploadBytes];
        var words = MemoryMarshal.Cast<byte, uint>(span: data.AsSpan());

        words[index: 0] = 7;
        words[index: 64] = 19;

        for (var index = 0; index < 4; index++)
        {
            words[index: 128 + index] = (uint)(2 * (index + 1));
            words[index: 132 + index] = (uint)(10 * (index + 1));
        }

        return data;
    }

    private static void ExecuteDescriptorTableProbe(
        nint queue,
        UtilityContext utility,
        nint root,
        nint pipeline,
        nint output,
        nint readback,
        DescriptorTableCache cache,
        ComputeBufferTable table,
        ulong ordinal,
        ReadOnlySpan<byte> input,
        ReadOnlySpan<uint> expected)
    {
        var lease = cache.TryAcquire(table: table)
            ?? throw new InvalidOperationException(message: "R52 descriptor table exhausted.");

        var upload = utility.Upload;
        var list = utility.List;
        var submitted = false;
        var completed = false;

        try
        {
            utility.PrepareVersionedUpload(data: input);

            var nativeHeap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
            var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
            {
                throw new InvalidOperationException(message: "R52 descriptor handles are invalid.");
            }

            var offset = checked((ulong)lease.DescriptorOffset * increment);

            cpu.ptr = checked(cpu.ptr + (nuint)offset);
            gpu.ptr = checked(gpu.ptr + offset);

            if (lease.RequiresMaterialization)
            {
                MaterializeTable(
                    cpu: cpu,
                    increment: increment,
                    upload: upload,
                    output: output,
                    table: table);

                cache.MarkMaterialized(lease: lease);
            }

            var commands = (ID3D12GraphicsCommandList*)list;

            // Reset the output from an independent, zero-filled range before each dispatch.
            // A skipped dispatch cannot pass by reading the previous dispatch's result.
            var copy = (delegate* unmanaged[Stdcall]<nint, nint, ulong, nint, ulong, ulong, void>)Slot(
                value: list,
                index: 15);

            TransitionHostResource(
                list: list,
                resource: output,
                before: 0,
                after: CopyDestination);

            copy(
                list,
                output,
                0,
                upload,
                544,
                DescriptorProbeOutputBytes);

            // UPLOAD remains GENERIC_READ; the DEFAULT output is explicitly transitioned.
            TransitionHostResource(
                list: list,
                resource: output,
                before: CopyDestination,
                after: UnorderedAccessResourceFlag);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &nativeHeap);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);

            commands->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            commands->SetComputeRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: gpu);

            commands->Dispatch(
                ThreadGroupCountX: 1,
                ThreadGroupCountY: 1,
                ThreadGroupCountZ: 1);

            TransitionHostResource(
                list: list,
                resource: output,
                before: UnorderedAccessResourceFlag,
                after: CopySource);

            copy(
                list,
                readback,
                0,
                output,
                0,
                DescriptorProbeOutputBytes);

            TransitionHostResource(
                list: list,
                resource: output,
                before: CopySource,
                after: 0);

            cache.MarkSubmitted(
                lease: lease,
                fence: ordinal);

            submitted = true;

            utility.SubmitAndWait(queue: queue);

            completed = true;

            cache.Collect(completedFence: ordinal);

            VerifyDescriptorProbeReadback(
                readback: readback,
                expected: expected);
        }
        catch (Exception exception)
        {
            if (submitted && !completed)
            {
                Environment.FailFast(
                    message: "R52 GPU completion is unproven; refusing descriptor/resource release.",
                    exception: exception);
            }

            if (!submitted)
            {
                cache.Cancel(lease: lease);
            }

            throw;
        }
    }

    private static void MaterializeTable(
        D3D12_CPU_DESCRIPTOR_HANDLE cpu,
        uint increment,
        nint upload,
        nint output,
        ComputeBufferTable table)
    {
        var uploadResource = (ID3D12Resource*)upload;
        var outputResource = (ID3D12Resource*)output;
        var address = uploadResource->GetGPUVirtualAddress();

        if (address == 0 || (address & 255UL) != 0)
        {
            throw new InvalidOperationException(message: "R52 constant buffer address is invalid.");
        }

        var cbv = new D3D12_CONSTANT_BUFFER_VIEW_DESC
        {
            BufferLocation = checked(address + table.Constant.Offset),
            SizeInBytes = checked((uint)table.Constant.Length)
        };

        _host->CreateConstantBufferView(
            pDesc: &cbv,
            DestDescriptor: cpu);

        cpu.ptr = checked(cpu.ptr + increment);

        // Native PC D3D12 view layout, checked against TerraFX structure sizes.
        var srv = new BufferShaderResourceView
        {
            Format = 42,
            Dimension = 1,
            Mapping = 5768,
            FirstElement = table.Input.Offset / 4,
            Elements = checked((uint)(table.Input.Length / 4))
        };

        _host->CreateShaderResourceView(
            pResource: uploadResource,
            pDesc: (D3D12_SHADER_RESOURCE_VIEW_DESC*)&srv,
            DestDescriptor: cpu);

        cpu.ptr = checked(cpu.ptr + increment);

        var uav = new BufferUnorderedAccessView
        {
            Format = 42,
            Dimension = 1,
            FirstElement = table.Output.Offset / 4,
            Elements = checked((uint)(table.Output.Length / 4))
        };

        _host->CreateUnorderedAccessView(
            pResource: outputResource,
            pCounterResource: null,
            pDesc: (D3D12_UNORDERED_ACCESS_VIEW_DESC*)&uav,
            DestDescriptor: cpu);
    }

    private static void VerifyDescriptorProbeReadback(
        nint readback,
        ReadOnlySpan<uint> expected)
    {
        var range = new HostRange { End = DescriptorProbeOutputBytes };
        var noWrite = default(HostRange);
        var mapped = (void*)null;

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
            operation: "R52 map readback");

        try
        {
            if (mapped == null
                || !new ReadOnlySpan<uint>(
                    pointer: mapped,
                    length: DescriptorProbeOutputBytes / sizeof(uint)).SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: "R52 CBV/SRV/UAV compute readback differs from expected values.");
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

    private static void CreateDescriptorComputePipeline(
        out nint root,
        out nint pipeline,
        string? source = null,
        byte[]? compiledBytecode = null)
    {
        root = 0;
        pipeline = 0;

        if (source != null && compiledBytecode != null)
        {
            throw new ArgumentException("Specify source or validated bytecode, not both.");
        }

        var shader = compiledBytecode ?? CompileHostShader(
                source: source ?? DescriptorProbeShader,
                profile: "cs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "R52 compute shader compilation failed.");

        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE1[3];

        for (var index = 0; index < 3; index++)
        {
            ranges[index] = new D3D12_DESCRIPTOR_RANGE1
            {
                RangeType = (D3D12_DESCRIPTOR_RANGE_TYPE)((index + 2) % 3),
                NumDescriptors = 1,
                BaseShaderRegister = 0,
                OffsetInDescriptorsFromTableStart = (uint)index
            };
        }

        var parameter = new D3D12_ROOT_PARAMETER1 { ParameterType = 0 };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 3,
            pDescriptorRanges = ranges
        };

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1,
            pParameters = &parameter
        };

        var blob = nint.Zero;
        var errors = nint.Zero;
        var nativeRoot = (void*)null;
        var nativePipeline = (void*)null;

        try
        {
            var resultCode = SerializeWorkbenchRoot(
                description: &description,
                blob: &blob,
                errors: &errors);

            if (errors != 0)
            {
                Console.Error.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            CheckHostResult(
                resultCode: resultCode,
                operation: "R52 root serialization");

            RequireHostObject(
                value: blob,
                name: "R52 root blob");

            var rootBytes = ReadShaderBlob(
                blob: blob,
                limit: 1024 * 1024);

            var rootId = RootSignatureId;

            fixed (byte* bytes = rootBytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: bytes,
                        size: (nuint)rootBytes.Length,
                        iid: &rootId,
                        root: &nativeRoot),
                    operation: "R52 root signature");
            }

            RequireHostObject(
                value: (nint)nativeRoot,
                name: "R52 root signature");

            var pipelineId = PipelineId;

            fixed (byte* bytes = shader)
            {
                var state = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)nativeRoot,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = bytes, BytecodeLength = (nuint)shader.Length }
                };

                CheckHostResult(
                    resultCode: CreateWorkbenchComputePipeline(
                        description: &state,
                        iid: &pipelineId,
                        pipeline: &nativePipeline),
                    operation: "R52 compute pipeline");
            }

            RequireHostObject(
                value: (nint)nativePipeline,
                name: "R52 compute pipeline");

            root = (nint)nativeRoot;
            pipeline = (nint)nativePipeline;

            nativeRoot = null;
            nativePipeline = null;
        }
        finally
        {
            ReleaseHostObject(value: (nint)nativePipeline);
            ReleaseHostObject(value: (nint)nativeRoot);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }
}
