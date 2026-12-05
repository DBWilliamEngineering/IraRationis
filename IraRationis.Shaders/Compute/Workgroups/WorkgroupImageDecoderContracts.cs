/*
 * @file WorkgroupImageDecoderContracts.cs
 * @description Verifies image instruction operand decoding and the reference admission boundary.
 * @author Damon William
 * @date 2026-12-05
 */

using System.Runtime.InteropServices;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupImageDecoderContracts
{
    private const uint QueryHeader = 0xF0381308;
    private const uint MipLoadHeader = 0xF0041108;
    private const uint MipLoadExtendedHeader = 0xF004110A;
    private const uint SamplerFieldBit = 1U << 21;
    private const uint HalfPrecisionAddressBit = 1U << 30;
    private const uint HalfPrecisionDataBit = 1U << 31;
    private const uint TextureFaultEnableBit = 1U << 16;
    private const uint CoherentBit = 1U << 13;
    private const uint EndProgram = 0xBF810000;
    private const int VectorRegisters = 64;

    internal static void Verify()
    {
        var query = Decode([QueryHeader, 0x00053B06, EndProgram]);
        Require(WorkgroupImageDecoder.TryDecode(query, 0, VectorRegisters, out var dimensions) &&
                dimensions == new WorkgroupImageAccess(20, 59, -1, -1, 6, 2) && dimensions.IsQuery,
            "The dimensions query must read one mip register and write consecutive width/height.");

        var load = Decode([MipLoadHeader, 0x00012514, EndProgram]);
        Require(WorkgroupImageDecoder.TryDecode(load, 0, VectorRegisters, out var texel) &&
                texel == new WorkgroupImageAccess(4, 37, 20, 21, 22, 1) && !texel.IsQuery,
            "A consecutive image load must read X, Y, and mip.");

        const uint extendedAddress = 0x1F07;
        var extended = Decode([MipLoadExtendedHeader, 0x00012514, extendedAddress, EndProgram]);
        Require(WorkgroupImageDecoder.TryDecode(extended, extendedAddress, VectorRegisters, out var nonSequential) &&
                nonSequential == new WorkgroupImageAccess(4, 37, 20, 7, 31, 1),
            "A non-sequential image load must decode both explicit address bytes in order.");

        VerifyRefusals(query, extended, extendedAddress);
    }

    private static void VerifyRefusals(Gfx10Instruction query, Gfx10Instruction extended, uint extendedAddress)
    {
        foreach (var flag in new[] { SamplerFieldBit, HalfPrecisionAddressBit, HalfPrecisionDataBit })
        {
            Reject(extended with { Word1 = extended.Word1 | flag }, extendedAddress);
        }

        foreach (var flag in new[] { TextureFaultEnableBit, CoherentBit })
        {
            Reject(extended with { Word0 = extended.Word0 | flag }, extendedAddress);
        }

        Reject(query with { Word1 = 0x00053F06 }, 0);
        Reject(query with { Word1 = 0x001A3B06 }, 0);
        Reject(query with { Word0 = QueryHeader ^ (1U << 9) }, 0);
        Reject(extended with { Bytes = 2 * sizeof(uint) }, extendedAddress);
        Reject(extended, extendedAddress | 0x10000U);
        Reject(extended, 0x4007U);
    }

    private static void Reject(Gfx10Instruction instruction, uint addressWord)
    {
        Require(!WorkgroupImageDecoder.TryDecode(instruction, addressWord, VectorRegisters, out _),
            "An unsupported image layout or register range was admitted.");
    }

    private static Gfx10Instruction Decode(uint[] words)
    {
        return Gfx10ControlFlow.Decode(MemoryMarshal.AsBytes(words.AsSpan()))[0];
    }

    private static void Require(bool condition, string failure)
    {
        if (!condition)
        {
            throw new InvalidOperationException(failure);
        }
    }
}
