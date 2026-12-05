// SPDX-License-Identifier: GPL-3.0-or-later
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

// Synchronous, DWORD-aligned reference memory operations. Typed conversions, TFE,
// GDS, sub-DWORD accesses and cache-mode-dependent behavior are not admitted.
internal static class WorkgroupMemoryForms
{
    internal static bool IsScalarLoad(Gfx10Instruction instruction)
    {
        var offsetRegister = instruction.Word1 >> 25;
        // S_LOAD uses signed immediate offsets; admit nonnegative aligned subset only.
        return instruction.Bytes == 8 && (offsetRegister < IntegerWorkgroupWave.OrdinaryScalarRegisters || offsetRegister == 125) &&
               (instruction.Word1 & 0x01F00003U) == 0;
    }

    internal static uint ScalarOffset(Gfx10Instruction instruction, uint register)
    {
        if ((register & 3U) != 0)
        {
            throw new InvalidDataException("Unaligned scalar offset is outside the reference memory contract.");
        }

        var immediate = instruction.Word1 & 0xFFFFFU;
        if (register > uint.MaxValue - immediate)
        {
            throw new InvalidDataException("Scalar offset overflow.");
        }

        return register + immediate;
    }

    internal static bool IsVectorBuffer(Gfx10Instruction instruction)
    {
        var offsetSelector = instruction.Word1 >> 24;
        // GLC is the return-value selector on atomics. All other advanced memory
        // modes are refused here; do not interpret LDS/TFE/DLC as ordinary accesses.
        return instruction.Bytes == 8 && (instruction.Word0 & 0x00038000U) == 0 &&
               (instruction.Word1 & 0x00E00000U) == 0 &&
               (offsetSelector < IntegerWorkgroupWave.OrdinaryScalarRegisters ||
                offsetSelector is >= 128 and <= 192 || offsetSelector == 125);
    }

    internal static int VectorWords(int opcode)
    {
        return (opcode & 3) switch
        {
            0 => 1, 1 => 2, 2 => 4, _ => 3
        };
    }

    internal static uint Atomic(int opcode, uint previous, uint operand)
    {
        return opcode switch
        {
            0x30 => operand,
            0x32 => unchecked(previous + operand),
            0x33 => unchecked(previous - operand),
            0x35 => unchecked((uint)Math.Min((int)previous, (int)operand)),
            0x36 => Math.Min(previous, operand),
            0x37 => unchecked((uint)Math.Max((int)previous, (int)operand)),
            0x38 => Math.Max(previous, operand),
            0x39 => previous & operand,
            0x3a => previous | operand,
            0x3b => previous ^ operand,
            _ => throw new InvalidDataException("Unsupported integer atomic.")
        };
    }
}
