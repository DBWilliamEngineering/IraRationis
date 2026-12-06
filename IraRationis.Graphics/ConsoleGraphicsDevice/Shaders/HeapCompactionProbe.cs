// /*
//  * @file HeapCompactionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\HeapCompactionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file HeapCompactionProbe.cs
 * @description Verifies captured heap compaction bindings and full authored outputs through guest submission.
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
    private const int CompactionProbeHeapBytes = 1_434_624;

    private const int CompactionProbeStatusBytes = 32;

    private const int CompactionProbeMoveBytes = 1_024;

    private const int CompactionProbeTableBytes = 128;

    private const uint CompactionProbeCanary = 0xA5A5A5A5;

    private static void VerifyHeapCompactionReplay(
        nint queue,
        nint allocator)
    {
        var shaderPath = Environment.GetEnvironmentVariable(variable: "IRX_HEAP_COMPACTION_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(value: shaderPath))
        {
            return;
        }

        var shaderFile = new FileInfo(fileName: shaderPath);

        var rootFile =
            new FileInfo(
                fileName: Path.Combine(
                    path1: shaderFile.DirectoryName!,
                    path2: $"root-{HeapCompactionProgram.RootHash}.bin"));

        if (!shaderFile.Exists
            || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes
            || !rootFile.Exists
            || rootFile.Length is <= 0 or > MaximumRootSignatureBytes)
        {
            throw new InvalidDataException(
                message: "Heap compaction probe requires the captured shader and neighboring root.");
        }

        var shader = File.ReadAllBytes(path: shaderFile.FullName);
        var rootBytes = File.ReadAllBytes(path: rootFile.FullName);
        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: shader));
        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader));

        if (!HeapCompactionProgram.IsSupportedContainer(hash: hash)
            || Convert.ToHexString(inArray: SHA256.HashData(source: rootBytes)) != HeapCompactionProgram.RootHash
            || programs is not [var native]
            || HeapCompactionProgram.Translate(program: native) is not { } program)
        {
            throw new InvalidDataException(message: "Heap compaction probe shader, root or binding identity refused.");
        }

        nint heap = 0, status = 0, moves = 0, list = 0, root = 0, pipeline = 0;

        try
        {
            var description = HostBufferDescription(bytes: CompactionProbeHeapBytes);
            description.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            heap = CreateTransferProbeResource(description: description);
            description.Width = CompactionProbeMoveBytes;
            moves = CreateTransferProbeResource(description: description);
            description.Width = CompactionProbeStatusBytes;
            description.Flags |= ObservedCpuUavAdditionalFlag;
            status = CreateTransferProbeResource(description: description);

            const int freeHeader = 16;
            const int freeFooter = 33;
            const int firstLiveHeader = 34;
            const int firstLiveFooter = 40;
            const int secondLiveHeader = 41;
            const int secondLiveFooter = 46;
            const uint freeBlock = 0x12000010;
            const uint firstLiveBlock = 0x80000005;
            const uint secondLiveBlock = 0x80000004;

            var heapAddress = ((ResourceObject*)heap)->Address;
            var statusAddress = ((ResourceObject*)status)->Address;
            var moveAddress = ((ResourceObject*)moves)->Address;

            Span<uint> heapWords = stackalloc uint[64];
            Span<uint> statusWords = stackalloc uint[CompactionProbeStatusBytes / sizeof(uint)];
            Span<uint> moveWords = stackalloc uint[CompactionProbeMoveBytes / sizeof(uint)];

            heapWords.Fill(value: CompactionProbeCanary);
            statusWords.Fill(value: CompactionProbeCanary);
            moveWords.Fill(value: CompactionProbeCanary);

            heapWords[index: freeHeader] = heapWords[index: freeFooter] = freeBlock;
            heapWords[index: firstLiveHeader] = heapWords[index: firstLiveFooter] = firstLiveBlock;
            heapWords[index: secondLiveHeader] = heapWords[index: secondLiveFooter] = secondLiveBlock;

            WriteGuestBufferWords(
                address: heapAddress,
                words: heapWords);

            WriteGuestBufferWords(
                address: statusAddress,
                words: statusWords);

            WriteGuestBufferWords(
                address: moveAddress,
                words: moveWords);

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
                        operation: "heap compaction probe guest root");

                    RequireHostObject(
                        value: root,
                        name: "heap compaction probe guest root");

                    var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };

                    CheckHostResult(
                        resultCode: CreateComputePipelineCore(
                            description: &compute,
                            extensionCount: 0,
                            iid: &pipelineId,
                            output: &pipeline),
                        operation: "heap compaction probe guest pipeline");

                    RequireHostObject(
                        value: pipeline,
                        name: "heap compaction probe guest pipeline");
                }
            }

            var tableBytes = stackalloc byte[CompactionProbeTableBytes];
            var table = (ulong)(nuint)tableBytes;
            var bindings = program.Bindings;

            RecordRawCoalescingProbeView(
                resource: heap,
                handle: table + bindings.Heap,
                bytes: CompactionProbeHeapBytes);

            RecordRawCoalescingProbeView(
                resource: status,
                handle: table + bindings.Status,
                bytes: CompactionProbeStatusBytes);

            var moveView = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            };

            moveView.Anonymous.Buffer.NumElements = CompactionProbeMoveBytes / HeapCompactionProgram.MoveStride;
            moveView.Anonymous.Buffer.StructureByteStride = HeapCompactionProgram.MoveStride;

            RecordDescriptor(
                kind: RawCoalescingUavToken,
                heapKind: 0,
                handle: table + bindings.Moves,
                resource: moves,
                counter: 0,
                description: (uint*)&moveView,
                words: RawCoalescingViewBytes / sizeof(uint));

            const uint unitsShift = 2;
            const uint splitBias = 2;
            const uint candidateCapacity = CompactionProbeMoveBytes / HeapCompactionProgram.MoveStride;

            var constants = stackalloc uint[HeapCompactionProgram.ConstantBytes / sizeof(uint)]
            {
                0, 0, 0, unitsShift, splitBias, sizeof(uint), freeHeader * sizeof(uint),
                secondLiveFooter * sizeof(uint), candidateCapacity, 0, 0, 0
            };

            var constantAddress = (ulong)(nuint)constants;

            var cbv = stackalloc uint[3]
            {
                (uint)constantAddress, (uint)(constantAddress >> 32), HeapCompactionProgram.ConstantBytes
            };

            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;

            createCbv(
                0,
                cbv,
                table + bindings.Constants);

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "heap compaction probe list");

            RequireHostObject(
                value: list,
                name: "heap compaction probe list");

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindRootCore(
                self: list,
                root: root,
                compute: true);

            BindTableCore(
                self: list,
                slot: HeapCompactionProgram.TableSlot,
                handle: table,
                compute: true);

            if (!TryRecordColorLutCompute(
                    self: list,
                    coordinateX: 1,
                    coordinateY: 1,
                    coordinateZ: 1)
                || !TryReadMappingRecord(
                    address: heapAddress + freeHeader * sizeof(uint),
                    result: out uint beforeHeap)
                || !TryReadMappingRecord(
                    address: statusAddress,
                    result: out uint beforeStatus)
                || beforeHeap != freeBlock
                || beforeStatus != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    message: "Heap compaction recording refused or published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "heap compaction probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            const uint firstMovedTag = 0x93000004;
            const uint secondMovedTag = 0x94000005;
            const uint remainingTag = 0x14000003;
            const uint movedHeaderMarker = 0x010CA7E0;

            heapWords[index: 16] = heapWords[index: 21] = firstMovedTag;
            heapWords[index: 17] = movedHeaderMarker;
            heapWords[index: 22] = heapWords[index: 28] = secondMovedTag;
            heapWords[index: 23] = movedHeaderMarker;
            heapWords[index: 29] = heapWords[index: 33] = remainingTag;

            statusWords[index: 0] = 2;
            statusWords[index: 1] = statusWords[index: 2] = 1;

            moveWords[index: 0] = (secondLiveHeader + 1) * sizeof(uint);
            moveWords[index: 1] = (freeHeader + 1) * sizeof(uint);
            moveWords[index: 2] = (firstLiveHeader + 1) * sizeof(uint);
            moveWords[index: 3] = (22 + 1) * sizeof(uint);

            RequireCompactionProbeOutput(
                address: heapAddress,
                expected: heapWords,
                label: "heap metadata");

            RequireCompactionProbeOutput(
                address: statusAddress,
                expected: statusWords,
                label: "status");

            RequireCompactionProbeOutput(
                address: moveAddress,
                expected: moveWords,
                label: "move list");

            Console.WriteLine(
                value: $"[graphics-probe] Heap compaction {hash}: two moves, exact buffers and ordered writes passed.");

            VerifyHeapRelocationReplay(
                queue: queue,
                allocator: allocator,
                root: root,
                compactionPipeline: pipeline,
                compactionBindings: program.Bindings,
                heap: heap,
                status: status,
                moves: moves);
        }
        finally
        {
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref root);
            ReleaseProbe(value: ref moves);
            ReleaseProbe(value: ref status);
            ReleaseProbe(value: ref heap);
        }
    }

    private static void RequireCompactionProbeOutput(
        ulong address,
        ReadOnlySpan<uint> expected,
        string label)
    {
        Span<uint> actual = stackalloc uint[expected.Length];

        if (!TryReadGuestMemory(
                address: address,
                destination: MemoryMarshal.AsBytes(span: actual))
            || !actual.SequenceEqual(other: expected))
        {
            throw new InvalidOperationException(
                message: $"Heap compaction probe did not publish the expected {label}.");
        }
    }
}
