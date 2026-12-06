// /*
//  * @file HeapCompactionProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\HeapCompactionProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file HeapCompactionProgram.cs
 * @description Admits verified heap compaction workgroups and executes their exact integer program.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Security.Cryptography;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Compute.Workgroups;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public sealed class HeapCompactionProgram
{
    public const string ContainerHash = "9DCC2D66E3F66473418B9CFD2055512AB08CFC93B823EDB43EB9D08209149740";

    public const string AlternateContainerHash = "24C3F871D9C35ADDA83DADC0ABB68C8975FFA99C538E8AC900B809BD34AE80A0";

    public const string RootHash = RawBufferCoalescingCompiler.RootHash;

    public const uint TableSlot = RawBufferCoalescingCompiler.TableSlot;

    public const int ConstantBytes = 48;

    public const int StatusBytesWritten = 3 * sizeof(uint);

    public const int MoveStride = 2 * sizeof(uint);

    public const int MaximumBufferBytes = 16 * 1024 * 1024;

    private const string NativeHash = "ED26855B543EE5C3A9CF86C3F10BD6C3B2943AB16AF9C7297DF3B4A9B6D14626";

    private const string AlternateNativeHash = "8F61170D4A60A12C445DDC5655201BBBB2B44623CC0550DDEDB314C669D76A6C";

    private const uint UnorderedAccessKind = 3;

    private const uint ConstantKind = 2;

    private const uint RawAddressStride = 1;

    private const int LocalWords = 9 + 4 * 1024;

    private const int DescriptorBytes = 32;

    private readonly IntegerWorkgroupProgram _workgroup;

    private HeapCompactionProgram(
        HeapCompactionBindings bindings,
        IntegerWorkgroupProgram workgroup)
    {
        Bindings = bindings;
        _workgroup = workgroup;
    }

    public HeapCompactionBindings Bindings
    {
        get;
    }

    public static bool IsSupportedContainer(
        string hash)
    {
        return hash is ContainerHash or AlternateContainerHash;
    }

    public static HeapCompactionProgram? Translate(
        NativeProgram program)
    {
        if (program.Stage != NativeShaderStage.Compute
            || !program.Wave64
            || program.LocalBytes != LocalWords * sizeof(uint)
            || program.Threads is not [2 * IntegerWorkgroupWave.Lanes, 1, 1]
            || program.VectorRegisters != 26
            || program.ScalarRegisters != 34)
        {
            return null;
        }

        var registers = Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) switch
        {
            NativeHash => (Heap: 6U, Status: 9U, Moves: 8U, Constants: 5U),
            AlternateNativeHash => (Heap: 15U, Status: 18U, Moves: 17U, Constants: 17U),
            var _ => default((uint Heap, uint Status, uint Moves, uint Constants))
        };

        if (registers.Heap == 0)
        {
            return null;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);

        if (resources.Length != 4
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
                register: registers.Status,
                stride: StatusBytesWritten,
                offset: out var status)
            || status != DescriptorBytes
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Moves,
                stride: MoveStride,
                offset: out var moves)
            || moves != 2 * DescriptorBytes
            || !RawBufferCoalescingCompiler.TryFindBinding(
                resources: resources,
                roots: roots,
                kind: ConstantKind,
                register: registers.Constants,
                stride: 0,
                offset: out var constants)
            || constants != 3 * DescriptorBytes)
        {
            return null;
        }

        var bindings = new HeapCompactionBindings(
            Heap: heap,
            Status: status,
            Moves: moves,
            Constants: constants);

        var workgroup =
            IntegerWorkgroupProgram.Compile(
                code: program.Code,
                vectorRegisters: (int)program.VectorRegisters,
                localBytes: (int)program.LocalBytes);

        return new HeapCompactionProgram(
            bindings: bindings,
            workgroup: workgroup);
    }

    public void Execute(
        HeapCompactionStaging staging,
        Span<uint> words,
        Span<ulong> writes)
    {
        const int maximumWords = MaximumBufferBytes / sizeof(uint);

        if (staging.HeapWords is <= 0 or > maximumWords
            || staging.StatusWords is < StatusBytesWritten / sizeof(uint) or > maximumWords
            || staging.MoveWords is < MoveStride / sizeof(uint) or > maximumWords
            || staging.MoveWords % (MoveStride / sizeof(uint)) != 0
            || words.Length != staging.WordCount
            || writes.Length != staging.WriteMaskCount)
        {
            throw new ArgumentException(message: "Heap compaction staging does not match its declared buffer extents.");
        }

        ReadOnlySpan<IntegerWorkgroupBuffer> buffers =
        [
            new(
                Start: 0,
                Words: staging.HeapWords,
                Stride: RawAddressStride,
                Writable: true),
            new(
                Start: staging.StatusStart,
                Words: staging.StatusWords,
                Stride: StatusBytesWritten,
                Writable: true),
            new(
                Start: staging.MoveStart,
                Words: staging.MoveWords,
                Stride: MoveStride,
                Writable: true),
            new(
                Start: staging.ConstantStart,
                Words: ConstantBytes / sizeof(uint),
                Stride: 0,
                Writable: false)
        ];

        _workgroup.Execute(
            words: words,
            written: writes,
            buffers: buffers);
    }
}
