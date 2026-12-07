namespace IraRationis.Shaders.Native.Semantics;

/// <summary>Register admission policy for the currently supported scalar-mask subset.</summary>
internal static class ScalarMaskRegisterInfo
{
    internal const int FirstOrdinaryRegister = 0;

    internal const int OrdinaryRegisterLimit = 102;

    internal const int RegisterPairWidth = 2;

    internal const int RegisterPairAlignmentMask = RegisterPairWidth - 1;

    internal const int HighWordRegisterOffset = RegisterPairWidth - 1;

    internal const int VccLowSelector = 106;

    internal const int VccHighSelector = VccLowSelector + HighWordRegisterOffset;

    internal const int ExecLowSelector = 126;

    internal const int ExecHighSelector = ExecLowSelector + HighWordRegisterOffset;

    internal static bool IsRegister(
        int selector,
        bool pair)
    {
        if (pair)
        {
            return (selector
                        is >= FirstOrdinaryRegister
                        and <= OrdinaryRegisterLimit - RegisterPairWidth
                    && (selector & RegisterPairAlignmentMask) == FirstOrdinaryRegister)
                || selector is VccLowSelector or ExecLowSelector;
        }

        return selector
            is >= FirstOrdinaryRegister
            and < OrdinaryRegisterLimit
            or VccLowSelector
            or VccHighSelector
            or ExecLowSelector
            or ExecHighSelector;
    }

    internal static bool IsRegisterOperand(
        ScalarMaskOperand operand)
    {
        return operand.Kind
            is ScalarMaskOperandKind.Register
            or ScalarMaskOperandKind.RegisterPair;
    }

    internal static bool IsSpecial(
        ScalarMaskOperand operand)
    {
        return IsRegisterOperand(operand: operand)
            && operand.Selector >= OrdinaryRegisterLimit;
    }

    internal static bool IsHighSpecial(
        ScalarMaskOperand operand)
    {
        return IsRegisterOperand(operand: operand)
            && operand.Selector is VccHighSelector or ExecHighSelector;
    }

    internal static bool IsExec(
        ScalarMaskOperand operand)
    {
        return IsRegisterOperand(operand: operand)
            && operand.Selector is ExecLowSelector or ExecHighSelector;
    }
}
