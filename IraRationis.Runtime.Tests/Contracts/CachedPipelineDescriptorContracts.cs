// /*
//  * @file CachedPipelineDescriptorContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\CachedPipelineDescriptorContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file CachedPipelineDescriptorContracts.cs
 * @description Checks cached graphics and compute descriptor bounds and shader range decoding.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class CachedPipelineDescriptorContracts
{
    private const int GraphicsDescriptorBytes = 0x108;

    private const int ComputeDescriptorBytes = 0x48;

    private const int FirstShaderAddressOffset = 0x28;

    private const ulong RootAddress = 0x10000;

    private const ulong ProgramAddress = 0x20000;

    private const int ProgramBytes = 0x240;

    internal static void Run()
    {
        VerifyDescriptor(
            graphics: true,
            descriptorBytes: GraphicsDescriptorBytes);

        VerifyDescriptor(
            graphics: false,
            descriptorBytes: ComputeDescriptorBytes);

        Console.WriteLine(value: "Cached pipeline descriptor size, shader range and bounds contracts passed.");
    }

    private static void VerifyDescriptor(
        bool graphics,
        int descriptorBytes)
    {
        Span<byte> descriptor = stackalloc byte[descriptorBytes];
        descriptor.Clear();

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: descriptor,
            value: RootAddress);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: descriptor[FirstShaderAddressOffset..],
            value: ProgramAddress);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: descriptor[(FirstShaderAddressOffset + sizeof(ulong))..],
            value: ProgramBytes);

        Span<CachedPipelineRange> ranges =
            stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.MaximumRangeCount];

        if (!CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: ranges,
                root: out var root)
            || root != RootAddress
            || ranges[index: CachedPipelineDescriptorReader.ShaderRangeStart]
            != new CachedPipelineRange(
                Address: ProgramAddress,
                ByteCount: ProgramBytes)
            || ranges[index: CachedPipelineDescriptorReader.StateRangeIndex] != default)
        {
            throw new InvalidOperationException(
                message: "Cached pipeline descriptor did not resolve the expected root and program.");
        }

        if (CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor[..^1],
                graphics: graphics,
                ranges: ranges,
                root: out var _)
            || CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: [],
                root: out var _))
        {
            throw new InvalidOperationException(message: "Cached pipeline descriptor accepted incomplete storage.");
        }

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: descriptor[FirstShaderAddressOffset..],
            value: (ulong)nint.MaxValue);

        if (CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: ranges,
                root: out var _))
        {
            throw new InvalidOperationException(
                message: "Cached pipeline descriptor accepted an out-of-range payload.");
        }

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: descriptor[FirstShaderAddressOffset..],
            value: 0);

        if (CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: ranges,
                root: out var _))
        {
            throw new InvalidOperationException(
                message: "Cached pipeline descriptor accepted a missing payload pointer.");
        }
    }
}
