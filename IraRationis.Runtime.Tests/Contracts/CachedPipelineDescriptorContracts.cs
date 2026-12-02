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
        VerifyDescriptor(true, GraphicsDescriptorBytes);
        VerifyDescriptor(false, ComputeDescriptorBytes);

        Console.WriteLine("Cached pipeline descriptor size, shader range and bounds contracts passed.");
    }

    private static void VerifyDescriptor(bool graphics, int descriptorBytes)
    {
        Span<byte> descriptor = stackalloc byte[descriptorBytes];
        descriptor.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(descriptor, RootAddress);
        BinaryPrimitives.WriteUInt64LittleEndian(descriptor[FirstShaderAddressOffset..], ProgramAddress);
        BinaryPrimitives.WriteUInt64LittleEndian(descriptor[(FirstShaderAddressOffset + sizeof(ulong))..],
            ProgramBytes);

        Span<CachedPipelineRange> ranges =
            stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.MaximumRangeCount];

        if (!CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out var root) || root != RootAddress
            ||
            ranges[CachedPipelineDescriptorReader.ShaderRangeStart]
            != new CachedPipelineRange(ProgramAddress, ProgramBytes) ||
            ranges[CachedPipelineDescriptorReader.StateRangeIndex] != default)
        {
            throw new InvalidOperationException(
                "Cached pipeline descriptor did not resolve the expected root and program.");
        }

        if (CachedPipelineDescriptorReader.TryDecode(descriptor[..^1], graphics, ranges, out _) ||
            CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, [], out _))
        {
            throw new InvalidOperationException("Cached pipeline descriptor accepted incomplete storage.");
        }

        BinaryPrimitives.WriteUInt64LittleEndian(descriptor[FirstShaderAddressOffset..], (ulong)nint.MaxValue);

        if (CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out _))
        {
            throw new InvalidOperationException("Cached pipeline descriptor accepted an out-of-range payload.");
        }

        BinaryPrimitives.WriteUInt64LittleEndian(descriptor[FirstShaderAddressOffset..], 0);

        if (CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out _))
        {
            throw new InvalidOperationException("Cached pipeline descriptor accepted a missing payload pointer.");
        }
    }
}
