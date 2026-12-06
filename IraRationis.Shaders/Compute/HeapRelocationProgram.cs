// /*
//  * @file HeapRelocationProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\HeapRelocationProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file HeapRelocationProgram.cs
 * @description Validates captured relocation programs and applies their buffer copies and metadata updates.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers;
using System.Security.Cryptography;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public sealed class HeapRelocationProgram
{
    public const string ContainerHash = "150139F97A6E955FC5AC7ECE0DA7989096E8E120FBB922528D55266F28C9E912";

    public const string AlternateContainerHash = "F439B7585E7ECAB732369857712A7874475CC8B49BBE303E49DB8FD0B28E475C";

    public const string VfxStartIndexContainerHash =
        "7561253C06303D8AED31FF59D062EDBB18501FDF085F890FE44159A77E2A1554";

    public const string RootHash = HeapCompactionProgram.RootHash;

    public const uint TableSlot = HeapCompactionProgram.TableSlot;

    public const int ConstantBytes = HeapCompactionProgram.ConstantBytes;

    public const int MoveStride = HeapCompactionProgram.MoveStride;

    public const int MaximumMoves = 1024;

    private const string NativeHash = "D13D4A1D089B9631231AABE0BE874C7A12AB3DC0A4D3D74C3E5029E576EF73B0";

    private const string AlternateNativeHash = "B3762C7F923CCC80D3F5E3B18798C4C969A78F97FB87256E235E3DB0FD4AF94F";

    private const string VfxStartIndexNativeHash =
        "C1321B7A96CF5CB9937CA0B6277656200DBD9DE0FB36330B01A7E8D00881097D";

    private const int ByteAddressShift = 0;

    private const int HalfwordAddressShift = 1;

    private const uint UnorderedAccessKind = 3;

    private const uint ConstantKind = 2;

    private const uint RawAddressStride = 1;

    private const uint SizeMask = 0x00FFFFFF;

    private const uint AllocatedFlag = 0x80000000;

    private const int AllocationLocationWord = 1;

    private const int VectorCopyBytes = 4 * sizeof(uint);

    private const int MinimumHeaderBytes = sizeof(uint);

    private const int MaximumHeaderBytes = 64;

    private const int MaskBits = sizeof(ulong) * 8;

    private const int SizeShiftWord = 3;

    private const int HeaderBytesWord = 5;

    private const int BinOriginWord = 6;

    private const int BinCountWord = 9;

    private const int BinBytesWord = 10;

    private readonly int _locationStoreShift;

    private HeapRelocationProgram(
        HeapRelocationBindings bindings,
        int locationStoreShift)
    {
        Bindings = bindings;
        _locationStoreShift = locationStoreShift;
    }

    public HeapRelocationBindings Bindings
    {
        get;
    }

    public static bool IsSupportedContainer(
        string hash)
    {
        return hash is ContainerHash or AlternateContainerHash or VfxStartIndexContainerHash;
    }

    public static HeapRelocationProgram? Translate(
        NativeProgram program)
    {
        if (program.Stage != NativeShaderStage.Compute
            || !program.Wave64
            || program.Threads is not [64, 1, 1]
            || program.LocalBytes != VectorCopyBytes)
        {
            return null;
        }

        var registers = Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) switch
        {
            NativeHash => (Heap: 6U, Bins: 7U, Locations: 10U, Moves: 8U, Constants: 5U, Shift: ByteAddressShift),
            AlternateNativeHash => (Heap: 15U, Bins: 16U, Locations: 19U, Moves: 17U, Constants: 17U,
                Shift: ByteAddressShift),
            VfxStartIndexNativeHash => (Heap: 6U, Bins: 7U, Locations: 14U, Moves: 8U, Constants: 5U,
                Shift: HalfwordAddressShift),
            var _ => default((uint Heap, uint Bins, uint Locations, uint Moves, uint Constants, int Shift))
        };

        if (registers.Heap == 0)
        {
            return null;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);

        if (resources.Length != 5
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Heap,
                stride: RawAddressStride,
                offset: out var heap)
            || heap != 0
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Bins,
                stride: RawAddressStride,
                offset: out var bins)
            || bins != 32
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Locations,
                stride: RawAddressStride,
                offset: out var locations)
            || locations != 64
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Moves,
                stride: MoveStride,
                offset: out var moves)
            || moves != 96
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: ConstantKind,
                register: registers.Constants,
                stride: 0,
                offset: out var constants)
            || constants != 128)
        {
            return null;
        }

        return new HeapRelocationProgram(
            bindings: new HeapRelocationBindings(
                Heap: heap,
                Bins: bins,
                Locations: locations,
                Moves: moves,
                Constants: constants),
            locationStoreShift: registers.Shift);
    }

    public static int WriteMaskCount(
        int words)
    {
        return (words + MaskBits - 1) / MaskBits;
    }

    public void Execute(
        ReadOnlySpan<uint> constants,
        ReadOnlySpan<uint> moves,
        Span<uint> heap,
        Span<uint> bins,
        Span<uint> locations,
        Span<ulong> heapWrites,
        Span<ulong> binWrites,
        Span<ulong> locationWrites)
    {
        var count = moves.Length / (MoveStride / sizeof(uint));

        if (constants.Length != ConstantBytes / sizeof(uint)
            || moves.Length % (MoveStride / sizeof(uint)) != 0
            || count > MaximumMoves
            || heapWrites.Length != WriteMaskCount(words: heap.Length)
            || binWrites.Length != WriteMaskCount(words: bins.Length)
            || locationWrites.Length != WriteMaskCount(words: locations.Length))
        {
            throw new ArgumentException(message: "Heap relocation staging is inconsistent.");
        }

        var shift = (int)(constants[index: SizeShiftWord] & 31);
        var headerBytes = constants[index: HeaderBytesWord];
        var binOrigin = constants[index: BinOriginWord];
        var binCount = constants[index: BinCountWord];
        var binBytes = constants[index: BinBytesWord];

        if (headerBytes is < MinimumHeaderBytes or > MaximumHeaderBytes
            || headerBytes % sizeof(uint) != 0
            || binBytes == 0
            || binCount > bins.Length
            || (ulong)binCount * binBytes + binOrigin > uint.MaxValue)
        {
            throw new InvalidDataException(message: "Heap relocation parameters are outside the admitted heap layout.");
        }

        heapWrites.Clear();
        binWrites.Clear();
        locationWrites.Clear();

        if (count == 0)
        {
            return;
        }

        var stagedMoves = ArrayPool<HeapRelocationMove>.Shared.Rent(minimumLength: count);
        var touchedIntervals = ArrayPool<HeapRelocationInterval>.Shared.Rent(minimumLength: 2 * count);

        try
        {
            var plan = stagedMoves.AsSpan(
                start: 0,
                length: count);

            var intervals = touchedIntervals.AsSpan(
                start: 0,
                length: 2 * count);

            for (var index = 0; index < count; index++)
            {
                var source = moves[index: 2 * index];
                var destination = moves[index: 2 * index + 1];

                var move = ResolveMove(
                    heap: heap,
                    locationWords: locations.Length,
                    source: source,
                    destination: destination,
                    shift: shift,
                    headerBytes: headerBytes);

                var locationMask = 1UL << (move.Location % MaskBits);
                ref var locationWord = ref locationWrites[index: move.Location / MaskBits];

                if ((locationWord & locationMask) != 0)
                {
                    throw new InvalidDataException(
                        message: $"Heap relocations share allocation location {move.Location}.");
                }

                locationWord |= locationMask;
                plan[index: index] = move;

                intervals[index: 2 * index] = new HeapRelocationInterval(
                    Start: move.SourceHeader,
                    End: Math.Max(
                        val1: move.SourceFooter + 1,
                        val2: move.Source + move.CopyWords));

                intervals[index: 2 * index + 1] = new HeapRelocationInterval(
                    Start: move.DestinationHeader,
                    End: Math.Max(
                        val1: move.DestinationHeader + AllocationLocationWord + 1,
                        val2: move.Destination + move.CopyWords));
            }

            // O(n log n) proof that the independent workgroups can execute in any order.
            intervals.Sort(comparison: static (left, right) => left.Start.CompareTo(value: right.Start));

            for (var index = 1; index < intervals.Length; index++)
            {
                if (intervals[index: index - 1].End > intervals[index: index].Start)
                {
                    throw new InvalidDataException(
                        message: "Heap relocation workgroups overlap source or destination bytes.");
                }
            }

            foreach (var move in plan)
            {
                Store(
                    words: heap,
                    writes: heapWrites,
                    index: move.SourceHeader,
                    value: heap[index: move.SourceHeader] & ~AllocatedFlag);

                Store(
                    words: heap,
                    writes: heapWrites,
                    index: move.SourceFooter,
                    value: heap[index: move.SourceFooter] & ~AllocatedFlag);

                var destination = (uint)move.Destination * sizeof(uint);
                locations[index: move.Location] = destination >> _locationStoreShift;

                Store(
                    words: heap,
                    writes: heapWrites,
                    index: move.DestinationHeader + AllocationLocationWord,
                    value: (uint)move.Location * sizeof(uint));

                UpdateBin(
                    bins: bins,
                    writes: binWrites,
                    address: (uint)move.SourceHeader * sizeof(uint),
                    origin: binOrigin,
                    bytes: binBytes,
                    count: binCount);

                UpdateBin(
                    bins: bins,
                    writes: binWrites,
                    address: (uint)move.NextHeader * sizeof(uint),
                    origin: binOrigin,
                    bytes: binBytes,
                    count: binCount);

                heap
                    .Slice(
                        start: move.Source,
                        length: move.CopyWords)
                    .CopyTo(
                        destination: heap.Slice(
                            start: move.Destination,
                            length: move.CopyWords));

                MarkRange(
                    writes: heapWrites,
                    start: move.Destination,
                    count: move.CopyWords);
            }
        }
        finally
        {
            ArrayPool<HeapRelocationMove>.Shared.Return(array: stagedMoves);
            ArrayPool<HeapRelocationInterval>.Shared.Return(array: touchedIntervals);
        }
    }

    private static HeapRelocationMove ResolveMove(
        ReadOnlySpan<uint> heap,
        int locationWords,
        uint source,
        uint destination,
        int shift,
        uint headerBytes)
    {
        var totalBytes = (ulong)heap.Length * sizeof(uint);

        if (source < headerBytes
            || destination < headerBytes
            || source > totalBytes
            || destination > totalBytes
            || (source | destination) % sizeof(uint) != 0)
        {
            throw new InvalidDataException(
                message: $"Heap relocation addresses 0x{source:X} and 0x{destination:X} are invalid.");
        }

        var sourceHeader = (int)((source - headerBytes) / sizeof(uint));
        var destinationHeader = (int)((destination - headerBytes) / sizeof(uint));

        if (sourceHeader + AllocationLocationWord >= heap.Length
            || destinationHeader + AllocationLocationWord >= heap.Length)
        {
            throw new InvalidDataException(message: "Heap relocation metadata is outside its buffer.");
        }

        var sourceTag = heap[index: sourceHeader];
        var destinationTag = heap[index: destinationHeader];
        var sourceBytes = (ulong)(sourceTag & SizeMask) << shift;
        var destinationBytes = (ulong)(destinationTag & SizeMask) << shift;
        var sourceFooter = source + sourceBytes;
        var nextHeader = destination + destinationBytes + headerBytes;
        var copyBytes = (sourceBytes + VectorCopyBytes - 1) & ~(ulong)(VectorCopyBytes - 1);
        var locationOffset = heap[index: sourceHeader + AllocationLocationWord];

        if ((sourceTag & AllocatedFlag) == 0
            || (destinationTag & AllocatedFlag) == 0
            || sourceFooter % sizeof(uint) != 0
            || nextHeader % sizeof(uint) != 0
            || sourceFooter + sizeof(uint) > totalBytes
            || nextHeader > totalBytes
            || source + copyBytes > totalBytes
            || destination + copyBytes > nextHeader
            || locationOffset % sizeof(uint) != 0
            || locationOffset / sizeof(uint) >= locationWords)
        {
            throw new InvalidDataException(
                message: $"Heap relocation metadata at 0x{source:X} or 0x{destination:X} is invalid.");
        }

        return new HeapRelocationMove(
            Source: (int)(source / sizeof(uint)),
            Destination: (int)(destination / sizeof(uint)),
            CopyWords: (int)(copyBytes / sizeof(uint)),
            SourceHeader: sourceHeader,
            SourceFooter: (int)(sourceFooter / sizeof(uint)),
            DestinationHeader: destinationHeader,
            NextHeader: (int)(nextHeader / sizeof(uint)),
            Location: (int)(locationOffset / sizeof(uint)));
    }

    private static void UpdateBin(
        Span<uint> bins,
        Span<ulong> writes,
        uint address,
        uint origin,
        uint bytes,
        uint count)
    {
        if (address >= origin && (address - origin) / bytes < count)
        {
            var bin = (int)((address - origin) / bytes);

            Store(
                words: bins,
                writes: writes,
                index: bin,
                value: Math.Min(
                    val1: bins[index: bin],
                    val2: address));
        }
    }

    private static void Store(
        Span<uint> words,
        Span<ulong> writes,
        int index,
        uint value)
    {
        words[index: index] = value;
        writes[index: index / MaskBits] |= 1UL << (index % MaskBits);
    }

    private static void MarkRange(
        Span<ulong> writes,
        int start,
        int count)
    {
        while (count > 0)
        {
            var bit = start % MaskBits;

            var length = Math.Min(
                val1: MaskBits - bit,
                val2: count);

            var mask = ulong.MaxValue >> (MaskBits - length);
            writes[index: start / MaskBits] |= mask << bit;
            start += length;
            count -= length;
        }
    }
}
