// /*
//  * @file RawBufferCoalescingProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\RawBufferCoalescingProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file RawBufferCoalescingProbe.cs
 * @description Replays the captured native bindings with authored buffers through ordered guest submission.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RawCoalescingProbeDescriptorBytes = 96;

    private const int RawCoalescingProbeRecordBytes = 1_434_624;

    private const int RawCoalescingProbeBinBytes = 4_096;

    private static void VerifyRawBufferCoalescingReplay(
        nint queue,
        nint allocator)
    {
        var shaderPath = Environment.GetEnvironmentVariable(variable: "IRX_RAW_COALESCING_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(value: shaderPath))
        {
            return;
        }

        var shaderFile = new FileInfo(fileName: shaderPath);

        var rootFile = new FileInfo(
            fileName: Path.Combine(
                path1: shaderFile.DirectoryName!,
                path2: $"root-{RawBufferCoalescingCompiler.RootHash}.bin"));

        if (!shaderFile.Exists
            || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes
            || !rootFile.Exists
            || rootFile.Length is <= 0 or > MaximumRootSignatureBytes)
        {
            throw new InvalidDataException(
                message: "Raw coalescing probe requires the captured shader and neighboring root.");
        }

        var shader = File.ReadAllBytes(path: shaderFile.FullName);
        var rootBytes = File.ReadAllBytes(path: rootFile.FullName);
        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader));

        if (!RawBufferCoalescingCompiler.IsSupportedContainer(
                hash: Convert.ToHexString(inArray: SHA256.HashData(source: shader)))
            || Convert.ToHexString(inArray: SHA256.HashData(source: rootBytes)) != RawBufferCoalescingCompiler.RootHash
            || programs is not [var program]
            || !RawBufferCoalescingCompiler.TryReadBindings(
                program: program,
                heapOffset: out var recordOffset,
                binsOffset: out var binOffset,
                constantOffset: out var constantOffset))
        {
            throw new InvalidDataException(message: "Raw coalescing probe shader, root, or binding identity refused.");
        }

        nint records = 0, bins = 0, list = 0, root = 0, pipeline = 0;

        try
        {
            var recordDescription = HostBufferDescription(bytes: RawCoalescingProbeRecordBytes);
            recordDescription.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            var binDescription = recordDescription;
            binDescription.Width = RawCoalescingProbeBinBytes;
            records = CreateTransferProbeResource(description: recordDescription);
            bins = CreateTransferProbeResource(description: binDescription);
            var recordAddress = ((ResourceObject*)records)->Address;
            var binAddress = ((ResourceObject*)bins)->Address;
            const uint freeFlags = 0x12000000;
            const uint empty = uint.MaxValue;
            const uint outsideTheBinPrefix = 0x11223344;

            Span<uint> heap =
            [
                freeFlags | 2, 88, 0, 0, freeFlags | 2, 0, 0, 0,
                freeFlags | 2, 0, 0, 0, freeFlags | 2, 0, 0, 0
            ];

            WriteGuestBufferWords(
                address: recordAddress,
                words: heap);

            WriteGuestBufferWords(
                address: binAddress,
                words: [0, 16, 32, 48, outsideTheBinPrefix]);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            {
                fixed (byte* code = shader)
                {
                    CheckHostResult(
                        resultCode: createRoot(
                            0,
                            0,
                            signature,
                            (nuint)rootBytes.Length,
                            &rootId,
                            &root),
                        operation: "raw coalescing probe guest root");

                    RequireHostObject(
                        value: root,
                        name: "raw coalescing probe guest root");

                    var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };

                    CheckHostResult(
                        resultCode: CreateComputePipelineCore(
                            description: &compute,
                            extensionCount: 0,
                            iid: &pipelineId,
                            output: &pipeline),
                        operation: "raw coalescing probe guest pipeline");

                    RequireHostObject(
                        value: pipeline,
                        name: "raw coalescing probe guest pipeline");
                }
            }

            var tableBytes = stackalloc byte[RawCoalescingProbeDescriptorBytes];
            var table = (ulong)(nuint)tableBytes;

            RecordRawCoalescingProbeView(
                resource: records,
                handle: table + recordOffset,
                bytes: RawCoalescingProbeRecordBytes);

            RecordRawCoalescingProbeView(
                resource: bins,
                handle: table + binOffset,
                bytes: RawCoalescingProbeBinBytes);

            var constants = stackalloc uint[RawBufferCoalescingParameters.ConstantBytes / sizeof(uint)];

            new Span<uint>(
                pointer: constants,
                length: RawBufferCoalescingParameters.ConstantBytes / sizeof(uint)).Clear();

            constants[3] = 2;
            constants[4] = 2;
            constants[5] = sizeof(uint);
            constants[9] = 4;
            constants[10] = 16;
            var constantAddress = (ulong)(nuint)constants;

            var cbv = stackalloc uint[3]
            {
                (uint)constantAddress, (uint)(constantAddress >> 32), RawBufferCoalescingParameters.ConstantBytes
            };

            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;

            createCbv(
                0,
                cbv,
                table + constantOffset);

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "raw coalescing probe list");

            RequireHostObject(
                value: list,
                name: "raw coalescing probe list");

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindRootCore(
                self: list,
                root: root,
                compute: true);

            BindTableCore(
                self: list,
                slot: RawBufferCoalescingCompiler.TableSlot,
                handle: table,
                compute: true);

            if (!TryRecordColorLutCompute(
                    self: list,
                    coordinateX: 1,
                    coordinateY: 1,
                    coordinateZ: 1)
                || !TryReadMappingRecord(
                    address: recordAddress,
                    result: out uint before)
                || before != (freeFlags | 2))
            {
                throw new InvalidOperationException(
                    message: "Raw coalescing recording refused or published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "raw coalescing probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            Span<uint> binWords = stackalloc uint[5];

            if (!TryReadGuestMemory(
                    address: recordAddress,
                    destination: MemoryMarshal.AsBytes(span: heap))
                || !TryReadGuestMemory(
                    address: binAddress,
                    destination: MemoryMarshal.AsBytes(span: binWords))
                || heap[index: 0] != (freeFlags | 14)
                || heap[index: 15] != (freeFlags | 14)
                || heap[index: 1] != 88
                || !binWords.SequenceEqual<uint>(other: [0, empty, empty, empty, outsideTheBinPrefix]))
            {
                throw new InvalidOperationException(
                    message: "Raw coalescing guest replay did not publish the expected records and bins.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Raw-buffer coalescing captured root and ordered guest writes passed.");
        }
        finally
        {
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref root);
            ReleaseProbe(value: ref bins);
            ReleaseProbe(value: ref records);
        }
    }

    private static void RecordRawCoalescingProbeView(
        nint resource,
        ulong handle,
        uint bytes)
    {
        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };

        view.Anonymous.Buffer.NumElements = bytes / sizeof(uint);
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        RecordDescriptor(
            kind: RawCoalescingUavToken,
            heapKind: 0,
            handle: handle,
            resource: resource,
            counter: 0,
            description: (uint*)&view,
            words: RawCoalescingViewBytes / sizeof(uint));
    }
}
