// /*
//  * @file WorkgroupImageDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupImageDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WorkgroupImageDecoder.cs
 * @description Resolves the operands of bounded RDNA2 2D mip loads and width/height queries.
 * @author Damon William
 * @date 2026-12-05
 * @details The AMD RDNA2 address layout uses unsigned X, Y, and mip VGPRs. Descriptor contents and texture authority belong to execution.
 */

using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

internal static class WorkgroupImageDecoder
{
    internal const int LoadMipOpcode = 0x01;

    internal const int GetResourceInfoOpcode = 0x0E;

    internal const int ResourceWords = 8;

    private const uint ImageEncoding = 0x3CU << 26;

    private const uint TwoDimensional = 1U << 3;

    private const uint UnnormalizedCoordinates = 1U << 12;

    private const uint OneExtraAddressWord = 1U << 1;

    private const uint RedComponent = 1U << 8;

    private const uint WidthAndHeight = 3U << 8;

    private const int OpcodeShift = 18;

    private const int OperandBits = 8;

    private const uint RegisterMask = 0xFF;

    private const int ResourceFieldShift = 16;

    private const uint ResourceFieldMask = 0x1F;

    private const int ResourceRegisterAlignment = 4;

    private const int MaximumVectorRegisters = 256;

    private const int NoCoordinateRegister = -1;

    private const int BaseInstructionBytes = 2 * sizeof(uint);

    private const uint QueryHeader = ImageEncoding
        | TwoDimensional
        | UnnormalizedCoordinates
        | WidthAndHeight
        | ((uint)GetResourceInfoOpcode << OpcodeShift);
    private const uint LoadHeader = ImageEncoding
        | TwoDimensional
        | UnnormalizedCoordinates
        | RedComponent
        | ((uint)LoadMipOpcode << OpcodeShift);

    private const uint ExtendedLoadHeader = LoadHeader | OneExtraAddressWord;

    private const uint UsedOperandWordBits = (ResourceFieldMask << ResourceFieldShift) | 0xFFFFU;

    private const uint UsedAddressWordBits = 0xFFFFU;

    internal static bool TryDecode(
        in Gfx10Instruction instruction,
        uint addressWord,
        int vectorRegisters,
        out WorkgroupImageAccess access)
    {
        access = default(WorkgroupImageAccess);

        if (vectorRegisters is < 1 or > MaximumVectorRegisters
            || instruction.Encoding != Gfx10Encoding.Mimg
            || instruction.Flow != Gfx10Flow.Next
            || (instruction.Word1 & ~UsedOperandWordBits) != 0)
        {
            return false;
        }

        var resource = (int)((instruction.Word1 >> ResourceFieldShift) & ResourceFieldMask) * ResourceRegisterAlignment;
        var destination = (int)((instruction.Word1 >> OperandBits) & RegisterMask);
        var address = (int)(instruction.Word1 & RegisterMask);

        if (resource + ResourceWords > IntegerWorkgroupWave.OrdinaryScalarRegisters
            || destination >= vectorRegisters
            || address >= vectorRegisters)
        {
            return false;
        }

        // These headers also require 256-bit resources and clear cache, fault and LOD warning flags.
        if (instruction.Opcode == GetResourceInfoOpcode
            && instruction.Word0 == QueryHeader
            && instruction.Bytes == BaseInstructionBytes
            && addressWord == 0
            && destination + 1 < vectorRegisters)
        {
            access = new WorkgroupImageAccess(
                ResourceRegister: resource,
                DestinationRegister: destination,
                XRegister: NoCoordinateRegister,
                YRegister: NoCoordinateRegister,
                LodRegister: address,
                ResultCount: 2);

            return true;
        }

        if (instruction.Opcode != LoadMipOpcode)
        {
            return false;
        }

        int coordinateY;
        int lod;

        if (instruction.Word0 == LoadHeader && instruction.Bytes == BaseInstructionBytes && addressWord == 0)
        {
            coordinateY = address + 1;
            lod = address + 2;
        }
        else if (instruction.Word0 == ExtendedLoadHeader
                 && instruction.Bytes == BaseInstructionBytes + sizeof(uint)
                 && (addressWord & ~UsedAddressWordBits) == 0)
        {
            coordinateY = (int)(addressWord & RegisterMask);
            lod = (int)((addressWord >> OperandBits) & RegisterMask);
        }
        else
        {
            return false;
        }

        if (coordinateY >= vectorRegisters || lod >= vectorRegisters)
        {
            return false;
        }

        access = new WorkgroupImageAccess(
            ResourceRegister: resource,
            DestinationRegister: destination,
            XRegister: address,
            YRegister: coordinateY,
            LodRegister: lod,
            ResultCount: 1);

        return true;
    }

    internal static uint AddressExtension(
        in Gfx10Instruction instruction,
        uint finalWord)
    {
        return instruction.Bytes > BaseInstructionBytes
            ? finalWord
            : 0;
    }
}
