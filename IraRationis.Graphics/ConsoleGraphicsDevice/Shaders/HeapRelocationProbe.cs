/*
 * @file HeapRelocationProbe.cs
 * @description Verifies that indirect relocation consumes live compaction arguments and moves the authored allocations.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Security.Cryptography;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RelocationProbeTableBytes = 160;
    private const int RelocationProbeSlabBytes = 64;
    private const int RelocationProbeHeapWords = 160;
    private const int RelocationProbeHeaderBytes = 8;
    private const int RelocationProbeUnitShift = 4;
    private const int RelocationProbeArenaStart = 128;
    private const int RelocationProbeFirstSource = 408;
    private const int RelocationProbeSecondSource = 504;
    private const int RelocationProbeFirstTarget = 136;
    private const int RelocationProbeSecondTarget = 216;
    private const int RelocationProbeFirstLocation = 20;
    private const int RelocationProbeSecondLocation = 24;

    private static void VerifyHeapRelocationReplay(nint queue, nint allocator, nint root, nint compactionPipeline,
        HeapCompactionBindings compactionBindings, nint heap, nint status, nint moves)
    {
        var shaderPath = Environment.GetEnvironmentVariable("IRX_HEAP_RELOCATION_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(shaderPath))
        {
            return;
        }

        var file = new FileInfo(shaderPath);

        if (!file.Exists || file.Length is <= 0 or > MaximumComputeShaderBytes)
        {
            throw new InvalidDataException("Heap relocation replay requires a captured shader.");
        }

        var shader = File.ReadAllBytes(file.FullName);
        var hash = Convert.ToHexString(SHA256.HashData(shader));
        var programs = NativeProgramReader.Read(ShaderContainer.Parse(shader));

        if (!HeapRelocationProgram.IsSupportedContainer(hash) ||
            programs is not [var program] || HeapRelocationProgram.Translate(program) is not { } relocation)
        {
            throw new InvalidDataException("Heap relocation replay shader or binding layout refused.");
        }

        VerifyIndirectDispatchPacketAuthority();

        nint pipeline = 0, signature = 0, list = 0, bins = 0, locations = 0;

        try
        {
            var description = HostBufferDescription(RelocationProbeSlabBytes);
            description.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            bins = CreateTransferProbeResource(description);
            description.Flags |= ObservedCpuUavAdditionalFlag;
            locations = CreateTransferProbeResource(description);

            var resultId = PipelineId;

            fixed (byte* code = shader)
            {
                var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };
                CheckHostResult(CreateComputePipelineCore(&compute, 0, &resultId, &pipeline),
                    "relocation probe pipeline");
                RequireHostObject(pipeline, "relocation probe pipeline");
            }

            var signatureId = CommandSignatureId;
            var signatureWords = stackalloc uint[SignatureArgumentDwords]
            {
                (uint)D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH, 0, 0, 0
            };
            var layout = new CommandSignatureDescription
            {
                Stride = IndirectDispatchSource.Bytes,
                Count = 1,
                Arguments = signatureWords
            };
            delegate* unmanaged[Stdcall]<nint, CommandSignatureDescription*, nint, Guid*, nint*, int> createSignature =
                &CreateCommandSignature;
            CheckHostResult(createSignature(0, &layout, 0, &signatureId, &signature),
                "relocation probe command signature");

            const int FirstLength = 5;
            const int SecondLength = 4;
            const uint FirstSourceTag = 0x81000005;
            const uint SecondSourceTag = 0x82000004;
            var heapAddress = ((ResourceObject*)heap)->Address;
            var statusAddress = ((ResourceObject*)status)->Address;
            var moveAddress = ((ResourceObject*)moves)->Address;
            var binAddress = ((ResourceObject*)bins)->Address;
            var locationAddress = ((ResourceObject*)locations)->Address;
            Span<uint> heapWords = stackalloc uint[RelocationProbeHeapWords];
            Span<uint> statusWords = stackalloc uint[CompactionProbeStatusBytes / sizeof(uint)];
            Span<uint> binsWords = stackalloc uint[RelocationProbeSlabBytes / sizeof(uint)];
            Span<uint> locationWords = stackalloc uint[RelocationProbeSlabBytes / sizeof(uint)];
            Span<uint> movesWords = stackalloc uint[CompactionProbeMoveBytes / sizeof(uint)];
            heapWords.Fill(CompactionProbeCanary);
            statusWords.Fill(CompactionProbeCanary);
            binsWords.Fill(uint.MaxValue);
            locationWords.Fill(CompactionProbeCanary);
            movesWords.Fill(CompactionProbeCanary);
            heapWords[RelocationProbeArenaStart / sizeof(uint)] = heapWords[392 / sizeof(uint)] = 0x12000010;

            PrepareRelocationProbeAllocation(heapWords, RelocationProbeFirstSource, FirstLength, FirstSourceTag,
                RelocationProbeFirstLocation);
            PrepareRelocationProbeAllocation(heapWords, RelocationProbeSecondSource, SecondLength, SecondSourceTag,
                RelocationProbeSecondLocation);

            WriteGuestBufferWords(heapAddress, heapWords);
            WriteGuestBufferWords(statusAddress, statusWords);
            WriteGuestBufferWords(moveAddress, movesWords);
            WriteGuestBufferWords(binAddress, binsWords);
            WriteGuestBufferWords(locationAddress, locationWords);

            var compactionTableBytes = stackalloc byte[CompactionProbeTableBytes];
            var relocationTableBytes = stackalloc byte[RelocationProbeTableBytes];
            var compactionTable = (ulong)(nuint)compactionTableBytes;
            var relocationTable = (ulong)(nuint)relocationTableBytes;
            var bindings = relocation.Bindings;
            RecordRawCoalescingProbeView(heap, compactionTable + compactionBindings.Heap, CompactionProbeHeapBytes);
            RecordRawCoalescingProbeView(status, compactionTable + compactionBindings.Status,
                CompactionProbeStatusBytes);
            RecordRelocationProbeMoves(moves, compactionTable + compactionBindings.Moves);
            RecordRawCoalescingProbeView(heap, relocationTable + bindings.Heap, CompactionProbeHeapBytes);
            RecordRawCoalescingProbeView(bins, relocationTable + bindings.Bins, RelocationProbeSlabBytes);
            RecordRawCoalescingProbeView(locations, relocationTable + bindings.Locations, RelocationProbeSlabBytes);
            RecordRelocationProbeMoves(moves, relocationTable + bindings.Moves);

            const int ScanEnd = RelocationProbeSecondSource + (SecondLength << RelocationProbeUnitShift);
            const int SplitBias = (2 * RelocationProbeHeaderBytes) >> RelocationProbeUnitShift;
            var constants = stackalloc uint[HeapRelocationProgram.ConstantBytes / sizeof(uint)]
            {
                0, 0, 0, RelocationProbeUnitShift, SplitBias, RelocationProbeHeaderBytes, RelocationProbeArenaStart,
                ScanEnd, CompactionProbeMoveBytes / HeapRelocationProgram.MoveStride,
                RelocationProbeSlabBytes / sizeof(uint),
                RelocationProbeSlabBytes, 0
            };
            var constantAddress = (ulong)(nuint)constants;
            var cbv = stackalloc uint[3]
                { (uint)constantAddress, (uint)(constantAddress >> 32), HeapRelocationProgram.ConstantBytes };
            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;
            createCbv(0, cbv, compactionTable + compactionBindings.Constants);
            createCbv(0, cbv, relocationTable + bindings.Constants);

            var listId = HostListId;
            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator,
                0, &listId, &list), "relocation probe list");
            RequireHostObject(list, "relocation probe list");
            BindRootCore(list, root, true);
            BindPipelineCore(list, compactionPipeline);
            BindTableCore(list, HeapCompactionProgram.TableSlot, compactionTable, true);

            if (!TryRecordColorLutCompute(list, 1, 1, 1))
            {
                throw new InvalidOperationException("Heap relocation probe producer refused.");
            }

            BindPipelineCore(list, pipeline);
            BindTableCore(list, HeapRelocationProgram.TableSlot, relocationTable, true);

            if (!TryRecordIndirectDispatch(list, signature, 1, status, 0, 0, 0) ||
                !TryReadMappingRecord(statusAddress, out uint before) || before != CompactionProbeCanary)
            {
                throw new InvalidOperationException("Heap relocation probe read indirect arguments before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(list), "relocation probe close");
            SubmitWithCommandMemory(queue, list, Host(list));

            VerifyRelocationProbeAllocations(heapWords, FirstLength, SecondLength);
            binsWords[1] = 208;
            binsWords[2] = 304;
            binsWords[4] = 400;
            binsWords[5] = 496;
            var locationUnit = hash == HeapRelocationProgram.VfxStartIndexContainerHash ? sizeof(ushort) : sizeof(byte);
            locationWords[RelocationProbeFirstLocation / sizeof(uint)] =
                (uint)(RelocationProbeSecondTarget / locationUnit);
            locationWords[RelocationProbeSecondLocation / sizeof(uint)] =
                (uint)(RelocationProbeFirstTarget / locationUnit);
            statusWords[0] = 2;
            statusWords[1] = statusWords[2] = 1;
            movesWords[0] = RelocationProbeSecondSource;
            movesWords[1] = RelocationProbeFirstTarget;
            movesWords[2] = RelocationProbeFirstSource;
            movesWords[3] = RelocationProbeSecondTarget;

            RequireCompactionProbeOutput(heapAddress, heapWords, "relocated heap");
            RequireCompactionProbeOutput(binAddress, binsWords, "relocation bins");
            RequireCompactionProbeOutput(locationAddress, locationWords, "allocation locations");
            RequireCompactionProbeOutput(statusAddress, statusWords, "indirect arguments");
            RequireCompactionProbeOutput(moveAddress, movesWords, "relocation input list");
            Console.WriteLine(
                $"[graphics-probe] Heap relocation {hash}: indirect dispatch and two exact allocation moves passed.");

            if (!TryResolveIndirectDispatchSource(status, 0, IndirectDispatchSource.Bytes, out var emptyPacket))
            {
                throw new InvalidOperationException("Empty relocation probe packet unavailable.");
            }

            WriteGuestBufferWords(statusAddress, [0U, 1U, 1U]);
            // A zero invocation count must not inspect even a deliberately stale UAV.
            ExecuteHeapRelocation(queue, new HeapRelocationBoundary(relocation, default, default, default,
                default, 0, 0, emptyPacket, []));
            RequireCompactionProbeOutput(heapAddress, heapWords, "empty relocation preserves heap");
            RequireCompactionProbeOutput(binAddress, binsWords, "empty relocation preserves bins");
            RequireCompactionProbeOutput(locationAddress, locationWords, "empty relocation preserves locations");
            Console.WriteLine("[graphics-probe] Empty indirect relocation never accesses stale UAVs.");
        }
        finally
        {
            ReleaseProbe(ref list);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref signature);
            ReleaseProbe(ref bins);
            ReleaseProbe(ref locations);
        }
    }

    private static void VerifyIndirectDispatchPacketAuthority()
    {
        const uint packetOffset = sizeof(uint);
        var arguments = CreateTransferProbeResource(HostBufferDescription(RelocationProbeSlabBytes));

        try
        {
            if (!TryResolveIndirectDispatchSource(arguments, packetOffset, IndirectDispatchSource.Bytes, out var source))
            {
                throw new InvalidOperationException("Indirect packet probe could not resolve its CPU input.");
            }

            ReadOnlySpan<uint> expected = [2, 1, 1];
            WriteGuestBufferWords(source.Address, expected);

            Span<uint> readback = stackalloc uint[IndirectDispatchSource.Bytes / sizeof(uint) + 2];
            readback.Fill(CompactionProbeCanary);
            var packet = readback[1..^1];

            if (!TryReadIndirectDispatchPacket(source, packet, out var reason) || !packet.SequenceEqual(expected) ||
                readback[0] != CompactionProbeCanary || readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException($"Indirect packet probe read the wrong extent or bytes: {reason}.");
            }

            // The count lives in the first word, before the three argument words.
            if (!TryResolveIndirectDispatchSource(arguments, 0, sizeof(uint), out var countView))
            {
                throw new InvalidOperationException("Indirect count probe could not resolve its CPU input.");
            }

            var count = new IndirectDispatchCountSource(countView.Resource, countView.Generation,
                countView.Offset, countView.Address);
            var counted = source with { CountSource = count };

            WriteGuestBufferWords(count.Address, [0U]);

            if (!TryReadIndirectDispatchPacket(counted, packet, out reason) || packet.IndexOfAnyExcept(0U) >= 0 ||
                readback[0] != CompactionProbeCanary || readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException($"Zero count did not suppress the indirect packet: {reason}.");
            }

            // A valid zero count must not access a packet that has no invocations.
            if (!TryReadIndirectDispatchPacket(counted with { Generation = 0 }, packet, out reason) ||
                packet.IndexOfAnyExcept(0U) >= 0 || readback[0] != CompactionProbeCanary ||
                readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException($"Zero count did not suppress the unused stale packet: {reason}.");
            }

            WriteGuestBufferWords(count.Address, [uint.MaxValue]);

            if (!TryReadIndirectDispatchPacket(counted, packet, out reason) || !packet.SequenceEqual(expected))
            {
                throw new InvalidOperationException($"Nonzero count did not admit exactly one packet: {reason}.");
            }

            readback.Fill(CompactionProbeCanary);

            if (TryReadIndirectDispatchPacket(counted with { CountSource = count with { Generation = 0 } }, packet, out _) ||
                readback.IndexOfAnyExcept(CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException("Indirect count probe admitted a stale generation.");
            }

            readback.Fill(CompactionProbeCanary);

            if (TryReadIndirectDispatchPacket(source with { Generation = 0 }, packet, out _) ||
                readback.IndexOfAnyExcept(CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException("Indirect packet probe accepted a stale generation.");
            }

            CheckHostResult(MaterializeHostResource(arguments, out var host), "indirect packet probe host backing");
            RequireHostObject(host, "indirect packet probe host backing");

            if (TryReadIndirectDispatchPacket(source, packet, out _) ||
                readback.IndexOfAnyExcept(CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException("Indirect packet probe accepted a host-backed range.");
            }

            Console.WriteLine("[graphics-probe] Indirect packet bounds, retained generation, and CPU backing passed.");
        }
        finally
        {
            ReleaseProbe(ref arguments);
        }
    }

    private static void RecordRelocationProbeMoves(nint resource, ulong handle)
    {
        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };
        view.Anonymous.Buffer.NumElements = CompactionProbeMoveBytes / HeapRelocationProgram.MoveStride;
        view.Anonymous.Buffer.StructureByteStride = HeapRelocationProgram.MoveStride;
        RecordDescriptor(RawCoalescingUavToken, 0, handle, resource, 0, (uint*)&view,
            RawCoalescingViewBytes / sizeof(uint));
    }

    private static void PrepareRelocationProbeAllocation(Span<uint> heap, int source, int length, uint tag,
        int location)
    {
        var header = (source - RelocationProbeHeaderBytes) / sizeof(uint);
        var footer = (source + (length << RelocationProbeUnitShift)) / sizeof(uint);
        heap[header] = heap[footer] = tag;
        heap[header + 1] = (uint)location;

        for (var word = source / sizeof(uint); word < footer; word++)
        {
            heap[word] = (uint)word ^ tag;
        }
    }

    private static void VerifyRelocationProbeAllocations(Span<uint> expected, int firstLength, int secondLength)
    {
        const uint FirstMovedTag = 0x93000004;
        const uint SecondMovedTag = 0x94000005;
        const uint RemainingTag = 0x14000005;
        const uint MovedFooterMarker = 0xF0070000;
        expected[128 / sizeof(uint)] = expected[200 / sizeof(uint)] = FirstMovedTag;
        expected[132 / sizeof(uint)] = RelocationProbeSecondLocation;
        expected[204 / sizeof(uint)] = MovedFooterMarker;
        expected[208 / sizeof(uint)] = expected[296 / sizeof(uint)] = SecondMovedTag;
        expected[212 / sizeof(uint)] = RelocationProbeFirstLocation;
        expected[300 / sizeof(uint)] = MovedFooterMarker;
        expected[304 / sizeof(uint)] = expected[392 / sizeof(uint)] = RemainingTag;
        expected[400 / sizeof(uint)] = expected[488 / sizeof(uint)] = 0x01000005;
        expected[496 / sizeof(uint)] = expected[568 / sizeof(uint)] = 0x02000004;
        expected.Slice(RelocationProbeSecondSource / sizeof(uint),
                (secondLength << RelocationProbeUnitShift) / sizeof(uint))
            .CopyTo(expected[(RelocationProbeFirstTarget / sizeof(uint))..]);
        expected.Slice(RelocationProbeFirstSource / sizeof(uint),
                (firstLength << RelocationProbeUnitShift) / sizeof(uint))
            .CopyTo(expected[(RelocationProbeSecondTarget / sizeof(uint))..]);
    }
}
