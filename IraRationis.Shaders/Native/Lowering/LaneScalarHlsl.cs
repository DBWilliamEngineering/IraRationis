namespace IraRationis.Shaders.Native.Lowering;

internal static class LaneScalarHlsl
{
    internal static string Value(int opcode, string a, string b, string c)
    {
        return opcode switch
        {
            0 or 2 => $"({a}+{b})",
            1 or 3 => $"({a}-{b})",
            4 => $"({a}+{b}+{c})",
            5 => $"({a}-{b}-{c})",
            6 => $"(asint({a})<asint({b})?{a}:{b})",
            7 => $"min({a},{b})",
            8 => $"(asint({a})>asint({b})?{a}:{b})",
            9 => $"max({a},{b})",
            0xa => $"({c}!=0u?{a}:{b})",
            0xe => $"({a}&{b})",
            0x10 => $"({a}|{b})",
            0x12 => $"({a}^{b})",
            0x14 => $"({a}&~{b})",
            0x16 => $"({a}|~{b})",
            0x18 => $"~({a}&{b})",
            0x1a => $"~({a}|{b})",
            0x1c => $"~({a}^{b})",
            0x1e => $"({a}<<({b}&31u))",
            0x20 => $"({a}>>({b}&31u))",
            0x22 => $"asuint(asint({a})>>({b}&31u))",
            0x26 => $"({a}*{b})",
            0x100 => $"~{a}",
            _ => throw new InvalidDataException("Unsupported scalar value operation.")
        };
    }

    internal static string Condition(int opcode, string a, string b, string c, string result)
    {
        // Match the existing scalar semantics: status is carry, borrow, signed overflow,
        // selection predicate or nonzero depending on opcode, not a generic result flag.
        var condition = opcode switch
        {
            0 => $"{result}<{a}",
            1 => $"{a}<{b}",
            2 => $"((~({a}^{b})&({a}^{result}))&0x80000000u)!=0u",
            3 => $"((({a}^{b})&({a}^{result}))&0x80000000u)!=0u",
            4 => $"({a}+{b})<{a} || {result}<({a}+{b})",
            5 => $"{a}<{b} || ({a}-{b})<{c}",
            6 => $"asint({a})<asint({b})",
            7 => $"{a}<{b}",
            8 => $"asint({a})>asint({b})",
            9 => $"{a}>{b}",
            0xe or 0x10 or 0x12 or 0x14 or 0x16 or 0x18 or 0x1a or 0x1c or 0x1e or 0x20 or 0x22 or 0x100 => $"{result}!=0u",
            _ => throw new InvalidDataException("Unsupported scalar status operation.")
        };
        return $"(({condition})?1u:0u)";
    }

    internal static string Compare(int opcode, string a, string b)
    {
        if (opcode < 6)
        {
            a = $"asint({a})";
            b = $"asint({b})";
        }
        var relation = (opcode % 6) switch
        {
            0 => "==", 1 => "!=", 2 => ">", 3 => ">=", 4 => "<", 5 => "<=",
            _ => throw new InvalidDataException("Unsupported scalar comparison.")
        };
        return $"(({a}{relation}{b})?1u:0u)";
    }
}
