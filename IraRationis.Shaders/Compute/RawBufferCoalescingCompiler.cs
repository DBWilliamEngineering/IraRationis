// /*
//  * @file RawBufferCoalescingCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\RawBufferCoalescingCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file RawBufferCoalescingCompiler.cs
 * @description Verifies the native workgroup and raw-buffer bindings before using the coalescing implementation.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Security.Cryptography;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public static class RawBufferCoalescingCompiler
{
    public const string ContainerHash = "4EF3414A232A1744C2ABBFDBFFD7C993733D27D75D57ECD6698428A45EA8D255";

    public const string AlternateRegisterContainerHash =
        "B0F8EC77D47004C0B6A4D1D1484CAD73FE3AD3E9A0320BF0BD18F2DE20AD7CE5";

    public const string RootHash = "D399D9BE39959CB1DA8E8EF936A7DA25519F9139C0DA0E78FAF4406DF1924076";

    private const string NativeHash = "2F1B7F0DE32DFE2EDC8C0F54893FB6A00E88FCE9EB88B9A068D38F317D1434B6";

    private const string AlternateRegisterNativeHash =
        "FF98CFE922DFBF266E186A2F88EFB2D4E3165AC31CB37BC55187FA6D5837E41E";

    private const uint TableKind = 3;

    private const uint ConstantKind = 2;

    private const uint UnorderedAccessKind = 3;

    public const uint TableSlot = 1;

    private const uint TableUserData = 5;

    public static bool IsSupportedContainer(
        string hash)
    {
        return hash is ContainerHash or AlternateRegisterContainerHash;
    }

    public static bool TryReadBindings(
        NativeProgram program,
        out ulong heapOffset,
        out ulong binsOffset,
        out ulong constantOffset)
    {
        heapOffset = binsOffset = constantOffset = 0;

        if (program.Stage != NativeShaderStage.Compute
            || !program.Wave64
            || program.Threads is not [RawBufferCoalescingParameters.MaximumBins, 1, 1]
            || program.LocalBytes != 3 * RawBufferCoalescingParameters.MaximumBins * sizeof(uint))
        {
            return false;
        }

        var registers = Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) switch
        {
            NativeHash => (Heap: 6U, Bins: 7U, Constants: 5U),
            AlternateRegisterNativeHash => (Heap: 15U, Bins: 16U, Constants: 17U),
            var _ => default((uint Heap, uint Bins, uint Constants))
        };

        if (registers.Heap == 0)
        {
            return false;
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);
        var roots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);

        return resources.Length == 3
            && TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Heap,
                stride: 1,
                offset: out heapOffset)
            && TryFindBinding(
                resources: resources,
                roots: roots,
                kind: UnorderedAccessKind,
                register: registers.Bins,
                stride: 1,
                offset: out binsOffset)
            && TryFindBinding(
                resources: resources,
                roots: roots,
                kind: ConstantKind,
                register: registers.Constants,
                stride: 0,
                offset: out constantOffset)
            && heapOffset != binsOffset
            && heapOffset != constantOffset
            && binsOffset != constantOffset;
    }

    internal static bool TryFindBinding(
        ReadOnlySpan<NativeResourceBinding> resources,
        ReadOnlySpan<NativeRootBinding> roots,
        uint kind,
        uint register,
        uint stride,
        out ulong offset)
    {
        offset = 0;

        if (!NativeBindingMetadata.TryFindUnique(
                bindings: resources,
                kind: kind,
                register: register,
                rootKind: TableKind,
                result: out var binding)
            || binding.Slot != TableSlot
            || binding.UserData != TableUserData
            || binding.ShapeOrStride != stride
            || binding.DescriptorDwords != 4
            || !binding.TryGetTableByteOffset(offset: out offset))
        {
            return false;
        }

        var matches = 0;

        foreach (var root in roots)
        {
            if (root.Kind == TableKind
                && root.Register == register
                && root.Slot == TableSlot
                && root.UserData == TableUserData
                && root.TableDword == binding.TableDword
                && root.ScalarRegisterCount == 1)
            {
                matches++;
            }
        }

        return matches == 1;
    }
}
