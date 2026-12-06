// /*
//  * @file HeapRelocationProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\HeapRelocationProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private static void VerifyHeapRelocationReplay(
        nint queue,
        nint allocator,
        nint root,
        nint compactionPipeline,
        HeapCompactionBindings compactionBindings,
        nint heap,
        nint status,
        nint moves)
    {
        var shaderPath = Environment.GetEnvironmentVariable(variable: "IRX_HEAP_RELOCATION_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(value: shaderPath))
        {
            return;
        }

        var file = new FileInfo(fileName: shaderPath);

        if (!file.Exists || file.Length is <= 0 or > MaximumComputeShaderBytes)
        {
            throw new InvalidDataException(message: "Heap relocation replay requires a captured shader.");
        }

        var shader = File.ReadAllBytes(path: file.FullName);
        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: shader));
        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: shader));

        if (!HeapRelocationProgram.IsSupportedContainer(hash: hash)
            || programs is not [var program]
            || HeapRelocationProgram.Translate(program: program) is not { } relocation)
        {
            throw new InvalidDataException(message: "Heap relocation replay shader or binding layout refused.");
        }

        VerifyIndirectDispatchPacketAuthority();

        nint pipeline = 0, signature = 0, list = 0, bins = 0, locations = 0;

        try
        {
            var description = HostBufferDescription(bytes: RelocationProbeSlabBytes);
            description.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            bins = CreateTransferProbeResource(description: description);
            description.Flags |= ObservedCpuUavAdditionalFlag;
            locations = CreateTransferProbeResource(description: description);

            var resultId = PipelineId;

            fixed (byte* code = shader)
            {
                var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };

                CheckHostResult(
                    resultCode: CreateComputePipelineCore(
                        description: &compute,
                        extensionCount: 0,
                        iid: &resultId,
                        output: &pipeline),
                    operation: "relocation probe pipeline");

                RequireHostObject(
                    value: pipeline,
                    name: "relocation probe pipeline");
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

            CheckHostResult(
                resultCode: createSignature(
                    0,
                    &layout,
                    0,
                    &signatureId,
                    &signature),
                operation: "relocation probe command signature");

            const int firstLength = 5;
            const int secondLength = 4;
            const uint firstSourceTag = 0x81000005;
            const uint secondSourceTag = 0x82000004;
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
            heapWords.Fill(value: CompactionProbeCanary);
            statusWords.Fill(value: CompactionProbeCanary);
            binsWords.Fill(value: uint.MaxValue);
            locationWords.Fill(value: CompactionProbeCanary);
            movesWords.Fill(value: CompactionProbeCanary);

            heapWords[index: RelocationProbeArenaStart / sizeof(uint)]
                = heapWords[index: 392 / sizeof(uint)] = 0x12000010;

            PrepareRelocationProbeAllocation(
                heap: heapWords,
                source: RelocationProbeFirstSource,
                length: firstLength,
                tag: firstSourceTag,
                location: RelocationProbeFirstLocation);

            PrepareRelocationProbeAllocation(
                heap: heapWords,
                source: RelocationProbeSecondSource,
                length: secondLength,
                tag: secondSourceTag,
                location: RelocationProbeSecondLocation);

            WriteGuestBufferWords(
                address: heapAddress,
                words: heapWords);

            WriteGuestBufferWords(
                address: statusAddress,
                words: statusWords);

            WriteGuestBufferWords(
                address: moveAddress,
                words: movesWords);

            WriteGuestBufferWords(
                address: binAddress,
                words: binsWords);

            WriteGuestBufferWords(
                address: locationAddress,
                words: locationWords);

            var compactionTableBytes = stackalloc byte[CompactionProbeTableBytes];
            var relocationTableBytes = stackalloc byte[RelocationProbeTableBytes];
            var compactionTable = (ulong)(nuint)compactionTableBytes;
            var relocationTable = (ulong)(nuint)relocationTableBytes;
            var bindings = relocation.Bindings;

            RecordRawCoalescingProbeView(
                resource: heap,
                handle: compactionTable + compactionBindings.Heap,
                bytes: CompactionProbeHeapBytes);

            RecordRawCoalescingProbeView(
                resource: status,
                handle: compactionTable + compactionBindings.Status,
                bytes: CompactionProbeStatusBytes);

            RecordRelocationProbeMoves(
                resource: moves,
                handle: compactionTable + compactionBindings.Moves);

            RecordRawCoalescingProbeView(
                resource: heap,
                handle: relocationTable + bindings.Heap,
                bytes: CompactionProbeHeapBytes);

            RecordRawCoalescingProbeView(
                resource: bins,
                handle: relocationTable + bindings.Bins,
                bytes: RelocationProbeSlabBytes);

            RecordRawCoalescingProbeView(
                resource: locations,
                handle: relocationTable + bindings.Locations,
                bytes: RelocationProbeSlabBytes);

            RecordRelocationProbeMoves(
                resource: moves,
                handle: relocationTable + bindings.Moves);

            const int scanEnd = RelocationProbeSecondSource + (secondLength << RelocationProbeUnitShift);
            const int splitBias = (2 * RelocationProbeHeaderBytes) >> RelocationProbeUnitShift;

            var constants = stackalloc uint[HeapRelocationProgram.ConstantBytes / sizeof(uint)]
            {
                0, 0, 0, RelocationProbeUnitShift, splitBias, RelocationProbeHeaderBytes, RelocationProbeArenaStart,
                scanEnd, CompactionProbeMoveBytes / HeapRelocationProgram.MoveStride,
                RelocationProbeSlabBytes / sizeof(uint),
                RelocationProbeSlabBytes, 0
            };

            var constantAddress = (ulong)(nuint)constants;

            var cbv = stackalloc uint[3]
                { (uint)constantAddress, (uint)(constantAddress >> 32), HeapRelocationProgram.ConstantBytes };

            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;

            createCbv(
                0,
                cbv,
                compactionTable + compactionBindings.Constants);

            createCbv(
                0,
                cbv,
                relocationTable + bindings.Constants);

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "relocation probe list");

            RequireHostObject(
                value: list,
                name: "relocation probe list");

            BindRootCore(
                self: list,
                root: root,
                compute: true);

            BindPipelineCore(
                self: list,
                pipeline: compactionPipeline);

            BindTableCore(
                self: list,
                slot: HeapCompactionProgram.TableSlot,
                handle: compactionTable,
                compute: true);

            if (!TryRecordColorLutCompute(
                    self: list,
                    coordinateX: 1,
                    coordinateY: 1,
                    coordinateZ: 1))
            {
                throw new InvalidOperationException(message: "Heap relocation probe producer refused.");
            }

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindTableCore(
                self: list,
                slot: HeapRelocationProgram.TableSlot,
                handle: relocationTable,
                compute: true);

            if (!TryRecordIndirectDispatch(
                    list: list,
                    signature: signature,
                    max: 1,
                    arguments: status,
                    offset: 0,
                    count: 0,
                    countOffset: 0)
                || !TryReadMappingRecord(
                    address: statusAddress,
                    result: out uint before)
                || before != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    message: "Heap relocation probe read indirect arguments before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "relocation probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            VerifyRelocationProbeAllocations(
                expected: heapWords,
                firstLength: firstLength,
                secondLength: secondLength);

            binsWords[index: 1] = 208;
            binsWords[index: 2] = 304;
            binsWords[index: 4] = 400;
            binsWords[index: 5] = 496;

            var locationUnit = hash == HeapRelocationProgram.VfxStartIndexContainerHash
                ? sizeof(ushort)
                : sizeof(byte);

            locationWords[index: RelocationProbeFirstLocation / sizeof(uint)] =
                (uint)(RelocationProbeSecondTarget / locationUnit);

            locationWords[index: RelocationProbeSecondLocation / sizeof(uint)] =
                (uint)(RelocationProbeFirstTarget / locationUnit);

            statusWords[index: 0] = 2;
            statusWords[index: 1] = statusWords[index: 2] = 1;
            movesWords[index: 0] = RelocationProbeSecondSource;
            movesWords[index: 1] = RelocationProbeFirstTarget;
            movesWords[index: 2] = RelocationProbeFirstSource;
            movesWords[index: 3] = RelocationProbeSecondTarget;

            RequireCompactionProbeOutput(
                address: heapAddress,
                expected: heapWords,
                label: "relocated heap");

            RequireCompactionProbeOutput(
                address: binAddress,
                expected: binsWords,
                label: "relocation bins");

            RequireCompactionProbeOutput(
                address: locationAddress,
                expected: locationWords,
                label: "allocation locations");

            RequireCompactionProbeOutput(
                address: statusAddress,
                expected: statusWords,
                label: "indirect arguments");

            RequireCompactionProbeOutput(
                address: moveAddress,
                expected: movesWords,
                label: "relocation input list");

            Console.WriteLine(
                value:
                $"[graphics-probe] Heap relocation {hash}: indirect dispatch and two exact allocation moves passed.");

            if (!TryResolveIndirectDispatchSource(
                    value: status,
                    offset: 0,
                    bytes: IndirectDispatchSource.Bytes,
                    source: out var emptyPacket))
            {
                throw new InvalidOperationException(message: "Empty relocation probe packet unavailable.");
            }

            WriteGuestBufferWords(
                address: statusAddress,
                words: [0U, 1U, 1U]);

            // A zero invocation count must not inspect even a deliberately stale UAV.
            ExecuteHeapRelocation(
                queue: queue,
                operation: new HeapRelocationBoundary(
                    Program: relocation,
                    Heap: default(CpuBufferView),
                    Bins: default(CpuBufferView),
                    Locations: default(CpuBufferView),
                    Moves: default(CpuBufferView),
                    ConstantHandle: 0,
                    DirectGroupCount: 0,
                    Indirect: emptyPacket,
                    Backing: []));

            RequireCompactionProbeOutput(
                address: heapAddress,
                expected: heapWords,
                label: "empty relocation preserves heap");

            RequireCompactionProbeOutput(
                address: binAddress,
                expected: binsWords,
                label: "empty relocation preserves bins");

            RequireCompactionProbeOutput(
                address: locationAddress,
                expected: locationWords,
                label: "empty relocation preserves locations");

            Console.WriteLine(value: "[graphics-probe] Empty indirect relocation never accesses stale UAVs.");
        }
        finally
        {
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref signature);
            ReleaseProbe(value: ref bins);
            ReleaseProbe(value: ref locations);
        }
    }

    private static void VerifyIndirectDispatchPacketAuthority()
    {
        const uint packetOffset = sizeof(uint);

        var arguments
            = CreateTransferProbeResource(description: HostBufferDescription(bytes: RelocationProbeSlabBytes));

        try
        {
            if (!TryResolveIndirectDispatchSource(
                    value: arguments,
                    offset: packetOffset,
                    bytes: IndirectDispatchSource.Bytes,
                    source: out var source))
            {
                throw new InvalidOperationException(message: "Indirect packet probe could not resolve its CPU input.");
            }

            ReadOnlySpan<uint> expected = [2, 1, 1];

            WriteGuestBufferWords(
                address: source.Address,
                words: expected);

            Span<uint> readback = stackalloc uint[IndirectDispatchSource.Bytes / sizeof(uint) + 2];
            readback.Fill(value: CompactionProbeCanary);
            var packet = readback[1..^1];

            if (!TryReadIndirectDispatchPacket(
                    source: source,
                    dimensions: packet,
                    reason: out var reason)
                || !packet.SequenceEqual(other: expected)
                || readback[index: 0] != CompactionProbeCanary
                || readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    message: $"Indirect packet probe read the wrong extent or bytes: {reason}.");
            }

            // The count lives in the first word, before the three argument words.
            if (!TryResolveIndirectDispatchSource(
                    value: arguments,
                    offset: 0,
                    bytes: sizeof(uint),
                    source: out var countView))
            {
                throw new InvalidOperationException(message: "Indirect count probe could not resolve its CPU input.");
            }

            var count = new IndirectDispatchCountSource(
                Resource: countView.Resource,
                Generation: countView.Generation,
                Offset: countView.Offset,
                Address: countView.Address);

            var counted = source with { CountSource = count };

            WriteGuestBufferWords(
                address: count.Address,
                words: [0U]);

            if (!TryReadIndirectDispatchPacket(
                    source: counted,
                    dimensions: packet,
                    reason: out reason)
                || packet.IndexOfAnyExcept(value: 0U) >= 0
                || readback[index: 0] != CompactionProbeCanary
                || readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    message: $"Zero count did not suppress the indirect packet: {reason}.");
            }

            // A valid zero count must not access a packet that has no invocations.
            if (!TryReadIndirectDispatchPacket(
                    source: counted with { Generation = 0 },
                    dimensions: packet,
                    reason: out reason)
                || packet.IndexOfAnyExcept(value: 0U) >= 0
                || readback[index: 0] != CompactionProbeCanary
                || readback[^1] != CompactionProbeCanary)
            {
                throw new InvalidOperationException(
                    message: $"Zero count did not suppress the unused stale packet: {reason}.");
            }

            WriteGuestBufferWords(
                address: count.Address,
                words: [uint.MaxValue]);

            if (!TryReadIndirectDispatchPacket(
                    source: counted,
                    dimensions: packet,
                    reason: out reason)
                || !packet.SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: $"Nonzero count did not admit exactly one packet: {reason}.");
            }

            readback.Fill(value: CompactionProbeCanary);

            if (TryReadIndirectDispatchPacket(
                    source: counted with { CountSource = count with { Generation = 0 } },
                    dimensions: packet,
                    reason: out var _)
                || readback.IndexOfAnyExcept(value: CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException(message: "Indirect count probe admitted a stale generation.");
            }

            readback.Fill(value: CompactionProbeCanary);

            if (TryReadIndirectDispatchPacket(
                    source: source with { Generation = 0 },
                    dimensions: packet,
                    reason: out var _)
                || readback.IndexOfAnyExcept(value: CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException(message: "Indirect packet probe accepted a stale generation.");
            }

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: arguments,
                    host: out var host),
                operation: "indirect packet probe host backing");

            RequireHostObject(
                value: host,
                name: "indirect packet probe host backing");

            if (TryReadIndirectDispatchPacket(
                    source: source,
                    dimensions: packet,
                    reason: out var _)
                || readback.IndexOfAnyExcept(value: CompactionProbeCanary) >= 0)
            {
                throw new InvalidOperationException(message: "Indirect packet probe accepted a host-backed range.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Indirect packet bounds, retained generation, and CPU backing passed.");
        }
        finally
        {
            ReleaseProbe(value: ref arguments);
        }
    }

    private static void RecordRelocationProbeMoves(
        nint resource,
        ulong handle)
    {
        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };

        view.Anonymous.Buffer.NumElements = CompactionProbeMoveBytes / HeapRelocationProgram.MoveStride;
        view.Anonymous.Buffer.StructureByteStride = HeapRelocationProgram.MoveStride;

        RecordDescriptor(
            kind: RawCoalescingUavToken,
            heapKind: 0,
            handle: handle,
            resource: resource,
            counter: 0,
            description: (uint*)&view,
            words: RawCoalescingViewBytes / sizeof(uint));
    }

    private static void PrepareRelocationProbeAllocation(
        Span<uint> heap,
        int source,
        int length,
        uint tag,
        int location)
    {
        var header = (source - RelocationProbeHeaderBytes) / sizeof(uint);
        var footer = (source + (length << RelocationProbeUnitShift)) / sizeof(uint);
        heap[index: header] = heap[index: footer] = tag;
        heap[index: header + 1] = (uint)location;

        for (var word = source / sizeof(uint); word < footer; word++)
        {
            heap[index: word] = (uint)word ^ tag;
        }
    }

    private static void VerifyRelocationProbeAllocations(
        Span<uint> expected,
        int firstLength,
        int secondLength)
    {
        const uint firstMovedTag = 0x93000004;
        const uint secondMovedTag = 0x94000005;
        const uint remainingTag = 0x14000005;
        const uint movedFooterMarker = 0xF0070000;
        expected[index: 128 / sizeof(uint)] = expected[index: 200 / sizeof(uint)] = firstMovedTag;
        expected[index: 132 / sizeof(uint)] = RelocationProbeSecondLocation;
        expected[index: 204 / sizeof(uint)] = movedFooterMarker;
        expected[index: 208 / sizeof(uint)] = expected[index: 296 / sizeof(uint)] = secondMovedTag;
        expected[index: 212 / sizeof(uint)] = RelocationProbeFirstLocation;
        expected[index: 300 / sizeof(uint)] = movedFooterMarker;
        expected[index: 304 / sizeof(uint)] = expected[index: 392 / sizeof(uint)] = remainingTag;
        expected[index: 400 / sizeof(uint)] = expected[index: 488 / sizeof(uint)] = 0x01000005;
        expected[index: 496 / sizeof(uint)] = expected[index: 568 / sizeof(uint)] = 0x02000004;

        expected
            .Slice(
                start: RelocationProbeSecondSource / sizeof(uint),
                length: (secondLength << RelocationProbeUnitShift) / sizeof(uint))
            .CopyTo(destination: expected[(RelocationProbeFirstTarget / sizeof(uint))..]);

        expected
            .Slice(
                start: RelocationProbeFirstSource / sizeof(uint),
                length: (firstLength << RelocationProbeUnitShift) / sizeof(uint))
            .CopyTo(destination: expected[(RelocationProbeSecondTarget / sizeof(uint))..]);
    }
}
