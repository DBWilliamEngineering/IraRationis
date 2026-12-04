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

    private HeapCompactionProgram(HeapCompactionBindings bindings, IntegerWorkgroupProgram workgroup)
    {
        Bindings = bindings;
        _workgroup = workgroup;
    }

    public HeapCompactionBindings Bindings
    {
        get;
    }

    public static bool IsSupportedContainer(string hash)
    {
        return hash is ContainerHash or AlternateContainerHash;
    }

    public static HeapCompactionProgram? Translate(NativeProgram program)
    {
        if (program.Stage != NativeShaderStage.Compute || !program.Wave64
                                                       || program.LocalBytes != LocalWords * sizeof(uint) ||
                                                       program.Threads is not [2 * IntegerWorkgroupWave.Lanes, 1, 1]
                                                       || program.VectorRegisters != 26 ||
                                                       program.ScalarRegisters != 34)
        {
            return null;
        }

        var registers = Convert.ToHexString(SHA256.HashData(program.Code)) switch
        {
            NativeHash => (Heap: 6U, Status: 9U, Moves: 8U, Constants: 5U),
            AlternateNativeHash => (Heap: 15U, Status: 18U, Moves: 17U, Constants: 17U),
            _ => default
        };

        if (registers.Heap == 0)
        {
            return null;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);

        if (resources.Length != 4 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Heap,
                RawAddressStride, out var heap) || heap != 0 ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Status,
                StatusBytesWritten, out var status) || status != DescriptorBytes ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, UnorderedAccessKind, registers.Moves,
                MoveStride, out var moves) || moves != 2 * DescriptorBytes ||
            !RawBufferCoalescingCompiler.TryFindBinding(resources, roots, ConstantKind, registers.Constants,
                0, out var constants) || constants != 3 * DescriptorBytes)
        {
            return null;
        }

        var bindings = new HeapCompactionBindings(heap, status, moves, constants);
        var workgroup =
            IntegerWorkgroupProgram.Compile(program.Code, (int)program.VectorRegisters, (int)program.LocalBytes);

        return new HeapCompactionProgram(bindings, workgroup);
    }

    public void Execute(HeapCompactionStaging staging, Span<uint> words, Span<ulong> writes)
    {
        const int MaximumWords = MaximumBufferBytes / sizeof(uint);

        if (staging.HeapWords is <= 0 or > MaximumWords ||
            staging.StatusWords is < StatusBytesWritten / sizeof(uint) or > MaximumWords ||
            staging.MoveWords is < MoveStride / sizeof(uint) or > MaximumWords ||
            staging.MoveWords % (MoveStride / sizeof(uint)) != 0 ||
            words.Length != staging.WordCount || writes.Length != staging.WriteMaskCount)
        {
            throw new ArgumentException("Heap compaction staging does not match its declared buffer extents.");
        }

        ReadOnlySpan<IntegerWorkgroupBuffer> buffers =
        [
            new(0, staging.HeapWords, RawAddressStride, true),
            new(staging.StatusStart, staging.StatusWords, StatusBytesWritten, true),
            new(staging.MoveStart, staging.MoveWords, MoveStride, true),
            new(staging.ConstantStart, ConstantBytes / sizeof(uint), 0, false)
        ];

        _workgroup.Execute(words, writes, buffers);
    }
}
