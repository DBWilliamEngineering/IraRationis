namespace IraRationis.Shaders.Native.Lowering;

/// <summary>Plain FP32 VALU with bit-preserving register transport. No modifiers, DPP,
/// SDWA, exceptional-value equivalence, or guest FP mode claims are implied by this test backend.</summary>
internal static class NativeFloatLaneInstruction
{
    private const int UnaryTag = 0x100;

    internal static bool TryDecode(Gfx10Instruction native, int vgprs, out LaneInstruction instruction)
    {
        instruction = default;
        var unary = native.Encoding == Gfx10Encoding.Vop1;
        var supported = unary
            ? native.Opcode is 5 or 6 or 0x20 or 0x21 or 0x22 or 0x23 or 0x24
            : native.Encoding == Gfx10Encoding.Vop2 && native.Opcode is 3 or 4 or 5 or 7 or 8;
        if (!supported || native.Flow != Gfx10Flow.Next)
        {
            return false;
        }
        var word = native.Word0;
        var destination = (int)((word >> 17) & 255u);
        var selector = word & 511u;
        if (destination >= vgprs || native.Bytes != (selector == 255 ? 8 : 4)
            || !TryOperand(selector, native.Word1, vgprs, out var first))
        {
            return false;
        }
        LaneOperand[] operands;
        if (unary)
        {
            operands = [first];
        }
        else
        {
            var second = (int)((word >> 9) & 255u);
            if (second >= vgprs)
            {
                return false;
            }
            operands = [first, LaneOperand.Read(NativeLaneDecoder.VectorBase + second)];
        }
        instruction = new LaneInstruction(LaneOperation.FloatVector,
            native.Opcode | (unary ? UnaryTag : 0), default, operands,
            [NativeLaneDecoder.VectorBase + destination]);
        return true;
    }

    private static bool TryOperand(uint selector, uint literal, int vgprs, out LaneOperand operand)
    {
        operand = default;
        if (selector < NativeLaneDecoder.ScalarCount)
        {
            operand = LaneOperand.Read((int)selector);
            return true;
        }
        if (selector >= 256 && selector - 256 < (uint)vgprs)
        {
            operand = LaneOperand.Read(NativeLaneDecoder.VectorBase + (int)(selector - 256));
            return true;
        }
        if (selector is >= 128 and <= 208)
        {
            operand = LaneOperand.Immediate(selector <= 192 ? selector - 128 : unchecked(192u - selector));
            return true;
        }
        if (selector == 255)
        {
            operand = LaneOperand.Immediate(literal);
            return true;
        }
        if (selector is >= 240 and <= 247)
        {
            var bits = selector switch
            {
                240 => 0x3f000000u, 241 => 0xbf000000u,
                242 => 0x3f800000u, 243 => 0xbf800000u,
                244 => 0x40000000u, 245 => 0xc0000000u,
                246 => 0x40800000u, _ => 0xc0800000u
            };
            operand = LaneOperand.Immediate(bits);
            return true;
        }
        return false;
    }

    internal static string Emit(int opcode, string a, string b)
    {
        var x = $"asfloat({a})";
        var y = $"asfloat({b})";
        return opcode switch
        {
            3 => $"asuint({x}+{y})",
            4 => $"asuint({x}-{y})",
            5 => $"asuint({y}-{x})",
            7 => $"(({x}==0.0f||{y}==0.0f)?0u:asuint({x}*{y}))",
            8 => $"asuint({x}*{y})",
            0x105 => $"asuint((float)asint({a}))",
            0x106 => $"asuint((float){a})",
            0x120 => $"asuint(frac({x}))",
            0x121 => $"asuint(trunc({x}))",
            0x122 => $"asuint(ceil({x}))",
            0x123 => $"asuint(round({x}))",
            0x124 => $"asuint(floor({x}))",
            _ => throw new InvalidDataException("Unrecognized FP32 operation.")
        };
    }
}
