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

    private static void VerifyHeapCompactionReplay(nint queue, nint allocator)
    {
        var shaderPath = Environment.GetEnvironmentVariable("IRX_HEAP_COMPACTION_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(shaderPath))
        {
            return;
        }

        var shaderFile = new FileInfo(shaderPath);
        var rootFile =
            new FileInfo(Path.Combine(shaderFile.DirectoryName!, $"root-{HeapCompactionProgram.RootHash}.bin"));

        if (!shaderFile.Exists || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes ||
            !rootFile.Exists || rootFile.Length is <= 0 or > MaximumRootSignatureBytes)
        {
            throw new InvalidDataException("Heap compaction probe requires the captured shader and neighboring root.");
        }

        var shader = File.ReadAllBytes(shaderFile.FullName);
        var rootBytes = File.ReadAllBytes(rootFile.FullName);
        var hash = Convert.ToHexString(SHA256.HashData(shader));
        var programs = NativeProgramReader.Read(ShaderContainer.Parse(shader));

        if (!HeapCompactionProgram.IsSupportedContainer(hash) ||
            Convert.ToHexString(SHA256.HashData(rootBytes)) != HeapCompactionProgram.RootHash ||
            programs is not [var native] || HeapCompactionProgram.Translate(native) is not { } program)
        {
            throw new InvalidDataException("Heap compaction probe shader, root or binding identity refused.");
        }

        nint heap = 0, status = 0, moves = 0, list = 0, root = 0, pipeline = 0;

        try
        {
            var description = HostBufferDescription(CompactionProbeHeapBytes);
            description.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            heap = CreateTransferProbeResource(description);
            description.Width = CompactionProbeMoveBytes;
            moves = CreateTransferProbeResource(description);
            description.Width = CompactionProbeStatusBytes;
            description.Flags |= ObservedCpuUavAdditionalFlag;
            status = CreateTransferProbeResource(description);

            const int FreeHeader = 16;
            const int FreeFooter = 33;
            const int FirstLiveHeader = 34;
            const int FirstLiveFooter = 40;
            const int SecondLiveHeader = 41;
            const int SecondLiveFooter = 46;
            const uint FreeBlock = 0x12000010;
            const uint FirstLiveBlock = 0x80000005;
            const uint SecondLiveBlock = 0x80000004;
            var heapAddress = ((ResourceObject*)heap)->Address;
            var statusAddress = ((ResourceObject*)status)->Address;
            var moveAddress = ((ResourceObject*)moves)->Address;
            Span<uint> heapWords = stackalloc uint[64];
            Span<uint> statusWords = stackalloc uint[CompactionProbeStatusBytes / sizeof(uint)];
            Span<uint> moveWords = stackalloc uint[CompactionProbeMoveBytes / sizeof(uint)];
            heapWords.Fill(CompactionProbeCanary);
            statusWords.Fill(CompactionProbeCanary);
            moveWords.Fill(CompactionProbeCanary);
            heapWords[FreeHeader] = heapWords[FreeFooter] = FreeBlock;
            heapWords[FirstLiveHeader] = heapWords[FirstLiveFooter] = FirstLiveBlock;
            heapWords[SecondLiveHeader] = heapWords[SecondLiveFooter] = SecondLiveBlock;
            WriteGuestBufferWords(heapAddress, heapWords);
            WriteGuestBufferWords(statusAddress, statusWords);
            WriteGuestBufferWords(moveAddress, moveWords);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            fixed (byte* code = shader)
            {
                CheckHostResult(createRoot(0, 0, signature, (nuint)rootBytes.Length, &rootId, &root),
                    "heap compaction probe guest root");
                RequireHostObject(root, "heap compaction probe guest root");
                var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };
                CheckHostResult(CreateComputePipelineCore(&compute, 0, &pipelineId, &pipeline),
                    "heap compaction probe guest pipeline");
                RequireHostObject(pipeline, "heap compaction probe guest pipeline");
            }

            var tableBytes = stackalloc byte[CompactionProbeTableBytes];
            var table = (ulong)(nuint)tableBytes;
            var bindings = program.Bindings;
            RecordRawCoalescingProbeView(heap, table + bindings.Heap, CompactionProbeHeapBytes);
            RecordRawCoalescingProbeView(status, table + bindings.Status, CompactionProbeStatusBytes);
            var moveView = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            };
            moveView.Anonymous.Buffer.NumElements = CompactionProbeMoveBytes / HeapCompactionProgram.MoveStride;
            moveView.Anonymous.Buffer.StructureByteStride = HeapCompactionProgram.MoveStride;
            RecordDescriptor(RawCoalescingUavToken, 0, table + bindings.Moves, moves, 0, (uint*)&moveView,
                RawCoalescingViewBytes / sizeof(uint));

            const uint UnitsShift = 2;
            const uint SplitBias = 2;
            const uint CandidateCapacity = CompactionProbeMoveBytes / HeapCompactionProgram.MoveStride;
            var constants = stackalloc uint[HeapCompactionProgram.ConstantBytes / sizeof(uint)]
            {
                0, 0, 0, UnitsShift, SplitBias, sizeof(uint), FreeHeader * sizeof(uint),
                SecondLiveFooter * sizeof(uint), CandidateCapacity, 0, 0, 0
            };
            var constantAddress = (ulong)(nuint)constants;
            var cbv = stackalloc uint[3]
            {
                (uint)constantAddress, (uint)(constantAddress >> 32), HeapCompactionProgram.ConstantBytes
            };
            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;
            createCbv(0, cbv, table + bindings.Constants);

            var listId = HostListId;
            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &listId, &list), "heap compaction probe list");
            RequireHostObject(list, "heap compaction probe list");
            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, true);
            BindTableCore(list, HeapCompactionProgram.TableSlot, table, true);

            if (!TryRecordColorLutCompute(list, 1, 1, 1) ||
                !TryReadMappingRecord(heapAddress + FreeHeader * sizeof(uint), out uint beforeHeap) ||
                !TryReadMappingRecord(statusAddress, out uint beforeStatus) ||
                beforeHeap != FreeBlock || beforeStatus != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    "Heap compaction recording refused or published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(list), "heap compaction probe close");
            SubmitWithCommandMemory(queue, list, Host(list));

            const uint FirstMovedTag = 0x93000004;
            const uint SecondMovedTag = 0x94000005;
            const uint RemainingTag = 0x14000003;
            const uint MovedHeaderMarker = 0x010CA7E0;
            heapWords[16] = heapWords[21] = FirstMovedTag;
            heapWords[17] = MovedHeaderMarker;
            heapWords[22] = heapWords[28] = SecondMovedTag;
            heapWords[23] = MovedHeaderMarker;
            heapWords[29] = heapWords[33] = RemainingTag;
            statusWords[0] = 2;
            statusWords[1] = statusWords[2] = 1;
            moveWords[0] = (SecondLiveHeader + 1) * sizeof(uint);
            moveWords[1] = (FreeHeader + 1) * sizeof(uint);
            moveWords[2] = (FirstLiveHeader + 1) * sizeof(uint);
            moveWords[3] = (22 + 1) * sizeof(uint);

            RequireCompactionProbeOutput(heapAddress, heapWords, "heap metadata");
            RequireCompactionProbeOutput(statusAddress, statusWords, "status");
            RequireCompactionProbeOutput(moveAddress, moveWords, "move list");

            Console.WriteLine(
                $"[graphics-probe] Heap compaction {hash}: two moves, exact buffers and ordered writes passed.");
            VerifyHeapRelocationReplay(queue, allocator, root, pipeline, program.Bindings, heap, status, moves);
        }
        finally
        {
            ReleaseProbe(ref list);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref root);
            ReleaseProbe(ref moves);
            ReleaseProbe(ref status);
            ReleaseProbe(ref heap);
        }
    }

    private static void RequireCompactionProbeOutput(ulong address, ReadOnlySpan<uint> expected, string label)
    {
        Span<uint> actual = stackalloc uint[expected.Length];

        if (!TryReadGuestMemory(address, MemoryMarshal.AsBytes(actual)) || !actual.SequenceEqual(expected))
        {
            throw new InvalidOperationException($"Heap compaction probe did not publish the expected {label}.");
        }
    }
}
