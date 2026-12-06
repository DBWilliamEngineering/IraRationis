// /*
//  * @file WorkgroupImageDecoderContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupImageDecoderContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
        var query = Decode(words: [QueryHeader, 0x00053B06, EndProgram]);

        Require(
            condition: WorkgroupImageDecoder.TryDecode(
                instruction: query,
                addressWord: 0,
                vectorRegisters: VectorRegisters,
                access: out var dimensions)
            && dimensions
            == new WorkgroupImageAccess(
                ResourceRegister: 20,
                DestinationRegister: 59,
                XRegister: -1,
                YRegister: -1,
                LodRegister: 6,
                ResultCount: 2)
            && dimensions.IsQuery,
            failure: "The dimensions query must read one mip register and write consecutive width/height.");

        var load = Decode(words: [MipLoadHeader, 0x00012514, EndProgram]);

        Require(
            condition: WorkgroupImageDecoder.TryDecode(
                instruction: load,
                addressWord: 0,
                vectorRegisters: VectorRegisters,
                access: out var texel)
            && texel
            == new WorkgroupImageAccess(
                ResourceRegister: 4,
                DestinationRegister: 37,
                XRegister: 20,
                YRegister: 21,
                LodRegister: 22,
                ResultCount: 1)
            && !texel.IsQuery,
            failure: "A consecutive image load must read X, Y, and mip.");

        const uint extendedAddress = 0x1F07;
        var extended = Decode(words: [MipLoadExtendedHeader, 0x00012514, extendedAddress, EndProgram]);

        Require(
            condition: WorkgroupImageDecoder.TryDecode(
                instruction: extended,
                addressWord: extendedAddress,
                vectorRegisters: VectorRegisters,
                access: out var nonSequential)
            && nonSequential
            == new WorkgroupImageAccess(
                ResourceRegister: 4,
                DestinationRegister: 37,
                XRegister: 20,
                YRegister: 7,
                LodRegister: 31,
                ResultCount: 1),
            failure: "A non-sequential image load must decode both explicit address bytes in order.");

        VerifyRefusals(
            query: query,
            extended: extended,
            extendedAddress: extendedAddress);
    }

    private static void VerifyRefusals(
        Gfx10Instruction query,
        Gfx10Instruction extended,
        uint extendedAddress)
    {
        foreach (var flag in new[] { SamplerFieldBit, HalfPrecisionAddressBit, HalfPrecisionDataBit })
        {
            Reject(
                instruction: extended with { Word1 = extended.Word1 | flag },
                addressWord: extendedAddress);
        }

        foreach (var flag in new[] { TextureFaultEnableBit, CoherentBit })
        {
            Reject(
                instruction: extended with { Word0 = extended.Word0 | flag },
                addressWord: extendedAddress);
        }

        Reject(
            instruction: query with { Word1 = 0x00053F06 },
            addressWord: 0);

        Reject(
            instruction: query with { Word1 = 0x001A3B06 },
            addressWord: 0);

        Reject(
            instruction: query with { Word0 = QueryHeader ^ (1U << 9) },
            addressWord: 0);

        Reject(
            instruction: extended with { Bytes = 2 * sizeof(uint) },
            addressWord: extendedAddress);

        Reject(
            instruction: extended,
            addressWord: extendedAddress | 0x10000U);

        Reject(
            instruction: extended,
            addressWord: 0x4007U);
    }

    private static void Reject(
        Gfx10Instruction instruction,
        uint addressWord)
    {
        Require(
            condition: !WorkgroupImageDecoder.TryDecode(
                instruction: instruction,
                addressWord: addressWord,
                vectorRegisters: VectorRegisters,
                access: out var _),
            failure: "An unsupported image layout or register range was admitted.");
    }

    private static Gfx10Instruction Decode(
        uint[] words)
    {
        return Gfx10ControlFlow
            .Decode(code: MemoryMarshal.AsBytes(span: words.AsSpan()))[0];
    }

    private static void Require(
        bool condition,
        string failure)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: failure);
        }
    }
}
