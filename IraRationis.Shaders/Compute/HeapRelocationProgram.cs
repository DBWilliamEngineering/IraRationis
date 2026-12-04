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

    private HeapRelocationProgram(HeapRelocationBindings bindings, int locationStoreShift)
    {
        Bindings = bindings;
        _locationStoreShift = locationStoreShift;
    }

    public HeapRelocationBindings Bindings
    {
        get;
    }

    public static bool IsSupportedContainer(string hash)
    {
        return hash is ContainerHash or AlternateContainerHash or VfxStartIndexContainerHash;
    }

    public static HeapRelocationProgram? Translate(NativeProgram program)
    {
        if (program.Stage != NativeShaderStage.Compute || !program.Wave64 ||
            program.Threads is not [64, 1, 1] || program.LocalBytes != VectorCopyBytes)
        {
            return null;
        }

        var registers = Convert.ToHexString(SHA256.HashData(program.Code)) switch
        {
            NativeHash => (Heap: 6U, Bins: 7U, Locations: 10U, Moves: 8U, Constants: 5U, Shift: ByteAddressShift),
            AlternateNativeHash => (Heap: 15U, Bins: 16U, Locations: 19U, Moves: 17U, Constants: 17U,
                Shift: ByteAddressShift),
            VfxStartIndexNativeHash => (Heap: 6U, Bins: 7U, Locations: 14U, Moves: 8U, Constants: 5U,
                Shift: HalfwordAddressShift),
            _ => default
        };

        if (registers.Heap == 0)
        {
            return null;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);

        if (resources.Length != 5 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Heap,
                RawAddressStride, out var heap) || heap != 0 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Bins,
                RawAddressStride, out var bins) || bins != 32 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Locations,
                RawAddressStride, out var locations) || locations != 64 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Moves,
                MoveStride, out var moves) || moves != 96 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, ConstantKind, registers.Constants,
                0, out var constants) || constants != 128)
        {
            return null;
        }

        return new HeapRelocationProgram(new HeapRelocationBindings(heap, bins, locations, moves, constants),
            registers.Shift);
    }

    public static int WriteMaskCount(int words)
    {
        return (words + MaskBits - 1) / MaskBits;
    }

    public void Execute(ReadOnlySpan<uint> constants, ReadOnlySpan<uint> moves, Span<uint> heap, Span<uint> bins,
        Span<uint> locations, Span<ulong> heapWrites, Span<ulong> binWrites, Span<ulong> locationWrites)
    {
        var count = moves.Length / (MoveStride / sizeof(uint));

        if (constants.Length != ConstantBytes / sizeof(uint) ||
            moves.Length % (MoveStride / sizeof(uint)) != 0 || count > MaximumMoves ||
            heapWrites.Length != WriteMaskCount(heap.Length) || binWrites.Length != WriteMaskCount(bins.Length) ||
            locationWrites.Length != WriteMaskCount(locations.Length))
        {
            throw new ArgumentException("Heap relocation staging is inconsistent.");
        }

        var shift = (int)(constants[SizeShiftWord] & 31);
        var headerBytes = constants[HeaderBytesWord];
        var binOrigin = constants[BinOriginWord];
        var binCount = constants[BinCountWord];
        var binBytes = constants[BinBytesWord];

        if (headerBytes is < MinimumHeaderBytes or > MaximumHeaderBytes || headerBytes % sizeof(uint) != 0 ||
            binBytes == 0 || binCount > bins.Length || (ulong)binCount * binBytes + binOrigin > uint.MaxValue)
        {
            throw new InvalidDataException("Heap relocation parameters are outside the admitted heap layout.");
        }

        heapWrites.Clear();
        binWrites.Clear();
        locationWrites.Clear();

        if (count == 0)
        {
            return;
        }

        var stagedMoves = ArrayPool<HeapRelocationMove>.Shared.Rent(count);
        var touchedIntervals = ArrayPool<HeapRelocationInterval>.Shared.Rent(2 * count);

        try
        {
            var plan = stagedMoves.AsSpan(0, count);
            var intervals = touchedIntervals.AsSpan(0, 2 * count);

            for (var index = 0; index < count; index++)
            {
                var source = moves[2 * index];
                var destination = moves[2 * index + 1];
                var move = ResolveMove(heap, locations.Length, source, destination, shift, headerBytes);
                var locationMask = 1UL << (move.Location % MaskBits);
                ref var locationWord = ref locationWrites[move.Location / MaskBits];

                if ((locationWord & locationMask) != 0)
                {
                    throw new InvalidDataException($"Heap relocations share allocation location {move.Location}.");
                }

                locationWord |= locationMask;
                plan[index] = move;
                intervals[2 * index] = new HeapRelocationInterval(move.SourceHeader,
                    Math.Max(move.SourceFooter + 1, move.Source + move.CopyWords));
                intervals[2 * index + 1] = new HeapRelocationInterval(move.DestinationHeader,
                    Math.Max(move.DestinationHeader + AllocationLocationWord + 1, move.Destination + move.CopyWords));
            }

            // O(n log n) proof that the independent workgroups can execute in any order.
            intervals.Sort(static (left, right) => left.Start.CompareTo(right.Start));

            for (var index = 1; index < intervals.Length; index++)
            {
                if (intervals[index - 1].End > intervals[index].Start)
                {
                    throw new InvalidDataException("Heap relocation workgroups overlap source or destination bytes.");
                }
            }

            foreach (var move in plan)
            {
                Store(heap, heapWrites, move.SourceHeader, heap[move.SourceHeader] & ~AllocatedFlag);
                Store(heap, heapWrites, move.SourceFooter, heap[move.SourceFooter] & ~AllocatedFlag);
                var destination = (uint)move.Destination * sizeof(uint);
                locations[move.Location] = destination >> _locationStoreShift;
                Store(heap, heapWrites, move.DestinationHeader + AllocationLocationWord,
                    (uint)move.Location * sizeof(uint));
                UpdateBin(bins, binWrites, (uint)move.SourceHeader * sizeof(uint), binOrigin, binBytes, binCount);
                UpdateBin(bins, binWrites, (uint)move.NextHeader * sizeof(uint), binOrigin, binBytes, binCount);
                heap.Slice(move.Source, move.CopyWords).CopyTo(heap.Slice(move.Destination, move.CopyWords));
                MarkRange(heapWrites, move.Destination, move.CopyWords);
            }
        }
        finally
        {
            ArrayPool<HeapRelocationMove>.Shared.Return(stagedMoves);
            ArrayPool<HeapRelocationInterval>.Shared.Return(touchedIntervals);
        }
    }

    private static HeapRelocationMove ResolveMove(ReadOnlySpan<uint> heap, int locationWords, uint source,
        uint destination, int shift, uint headerBytes)
    {
        var totalBytes = (ulong)heap.Length * sizeof(uint);

        if (source < headerBytes || destination < headerBytes || source > totalBytes || destination > totalBytes ||
            (source | destination) % sizeof(uint) != 0)
        {
            throw new InvalidDataException(
                $"Heap relocation addresses 0x{source:X} and 0x{destination:X} are invalid.");
        }

        var sourceHeader = (int)((source - headerBytes) / sizeof(uint));
        var destinationHeader = (int)((destination - headerBytes) / sizeof(uint));

        if (sourceHeader + AllocationLocationWord >= heap.Length ||
            destinationHeader + AllocationLocationWord >= heap.Length)
        {
            throw new InvalidDataException("Heap relocation metadata is outside its buffer.");
        }

        var sourceTag = heap[sourceHeader];
        var destinationTag = heap[destinationHeader];
        var sourceBytes = (ulong)(sourceTag & SizeMask) << shift;
        var destinationBytes = (ulong)(destinationTag & SizeMask) << shift;
        var sourceFooter = source + sourceBytes;
        var nextHeader = destination + destinationBytes + headerBytes;
        var copyBytes = (sourceBytes + VectorCopyBytes - 1) & ~(ulong)(VectorCopyBytes - 1);
        var locationOffset = heap[sourceHeader + AllocationLocationWord];

        if ((sourceTag & AllocatedFlag) == 0 || (destinationTag & AllocatedFlag) == 0 ||
            sourceFooter % sizeof(uint) != 0 || nextHeader % sizeof(uint) != 0 ||
            sourceFooter + sizeof(uint) > totalBytes || nextHeader > totalBytes ||
            source + copyBytes > totalBytes || destination + copyBytes > nextHeader ||
            locationOffset % sizeof(uint) != 0 || locationOffset / sizeof(uint) >= locationWords)
        {
            throw new InvalidDataException(
                $"Heap relocation metadata at 0x{source:X} or 0x{destination:X} is invalid.");
        }

        return new HeapRelocationMove((int)(source / sizeof(uint)), (int)(destination / sizeof(uint)),
            (int)(copyBytes / sizeof(uint)), sourceHeader, (int)(sourceFooter / sizeof(uint)), destinationHeader,
            (int)(nextHeader / sizeof(uint)), (int)(locationOffset / sizeof(uint)));
    }

    private static void UpdateBin(Span<uint> bins, Span<ulong> writes, uint address, uint origin, uint bytes,
        uint count)
    {
        if (address >= origin && (address - origin) / bytes < count)
        {
            var bin = (int)((address - origin) / bytes);
            Store(bins, writes, bin, Math.Min(bins[bin], address));
        }
    }

    private static void Store(Span<uint> words, Span<ulong> writes, int index, uint value)
    {
        words[index] = value;
        writes[index / MaskBits] |= 1UL << (index % MaskBits);
    }

    private static void MarkRange(Span<ulong> writes, int start, int count)
    {
        while (count > 0)
        {
            var bit = start % MaskBits;
            var length = Math.Min(MaskBits - bit, count);
            var mask = ulong.MaxValue >> (MaskBits - length);
            writes[start / MaskBits] |= mask << bit;
            start += length;
            count -= length;
        }
    }
}
