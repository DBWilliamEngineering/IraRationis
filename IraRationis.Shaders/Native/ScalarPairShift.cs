using System.Text;

namespace IraRationis.Shaders.Native;

// RDNA2 SOP2 31, 33, 35; the shift count is masked to six bits.
// Host HLSL uses two uints so this lowering does not require shader INT64.
internal static class ScalarPairShift
{
    internal const int Left = 0x1f;

    internal const int LogicalRight = 0x21;

    internal const int ArithmeticRight = 0x23;

    internal static ulong Apply(int opcode, ulong value, uint count)
    {
        var shift = (int)(count & 63U);
        return opcode switch
        {
            Left => value << shift,
            LogicalRight => value >> shift,
            ArithmeticRight => unchecked((ulong)(unchecked((long)value) >> shift)),
            var _ => throw new ArgumentOutOfRangeException(nameof(opcode))
        };
    }

    internal static void Emit(StringBuilder source, int opcode, string pair, string count)
    {
        source.AppendLine($"uint2 pairValue={pair}; uint pairShift={count}&63u; uint2 result=pairValue;");
        source.AppendLine("if(pairShift!=0u) { if(pairShift<32u) {");
        switch (opcode)
        {
            case Left:
                source.AppendLine("result=uint2(pairValue.x<<pairShift,(pairValue.y<<pairShift)|(pairValue.x>>(32u-pairShift)));");
                source.AppendLine("} else { result=uint2(0u,pairValue.x<<(pairShift-32u)); }");
                break;
            case LogicalRight:
                source.AppendLine("result=uint2((pairValue.x>>pairShift)|(pairValue.y<<(32u-pairShift)),pairValue.y>>pairShift);");
                source.AppendLine("} else { result=uint2(pairValue.y>>(pairShift-32u),0u); }");
                break;
            case ArithmeticRight:
                source.AppendLine("result=uint2((pairValue.x>>pairShift)|(pairValue.y<<(32u-pairShift)),asuint(asint(pairValue.y)>>pairShift));");
                source.AppendLine("} else { result=uint2(asuint(asint(pairValue.y)>>(pairShift-32u)),asuint(asint(pairValue.y)>>31u)); }");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(opcode));
        }

        source.AppendLine("} scc=(result.x|result.y)!=0u?1u:0u;");
    }

    internal static void VerifyContracts()
    {
        const ulong sign = 0x8000000000000000UL;
        if (Apply(Left, 1, 32) != 0x100000000UL
            || Apply(Left, 1, 63) != sign
            || Apply(Left, 1, 64) != 1
            || Apply(LogicalRight, sign, 63) != 1
            || Apply(LogicalRight, sign, 32) != 0x80000000UL
            || Apply(ArithmeticRight, sign, 63) != ulong.MaxValue
            || Apply(ArithmeticRight, sign, 32) != 0xffffffff80000000UL
            || Apply(ArithmeticRight, 0x7fffffffffffffffUL, 63) != 0)
        {
            throw new InvalidOperationException(message: "RDNA2 scalar pair shift contract failed.");
        }
    }
}
