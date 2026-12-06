// /*
//  * @file ConsoleInstructionDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\ConsoleInstructionDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Loader.Instructions;

public static class ConsoleInstructionDecoder
{
    public static ulong ExtractQuadword(
        ulong value,
        byte length,
        byte index)
    {
        var bits = GetFieldLength(length: length);
        var field = value >> (index & 63);

        return bits == 64
            ? field
            : field & ((1UL << bits) - 1);
    }

    public static ulong InsertQuadword(
        ulong destination,
        ulong source,
        byte length,
        byte index)
    {
        var bits = GetFieldLength(length: length);
        var shift = index & 63;

        var ones = bits == 64
            ? ulong.MaxValue
            : (1UL << bits) - 1;

        var mask = ones << shift;

        return (destination & ~mask) | (((source & ones) << shift) & mask);
    }

    public static ConsoleInstruction? Decode(
        ReadOnlySpan<byte> code)
    {
        var offset = 0;
        var operandSize = false;
        var hasF3 = false;
        var repeat = 0;
        var rex = 0;

        while (offset < code.Length)
        {
            var prefix = code[index: offset];

            if (prefix is >= 0x40 and <= 0x4F)
            {
                rex = prefix;

                offset++;

                continue;
            }

            var isPrefix = true;

            switch (prefix)
            {
                case 0x66:

                    operandSize = true;

                    break;

                case 0xF2:

                    repeat = 0xF2;

                    break;

                case 0xF3:

                    hasF3 = true;

                    repeat = 0xF3;

                    break;

                case 0x2E:
                case 0x3E:
                case 0x26:
                case 0x36:
                case 0x64:
                case 0x65:
                case 0x67:

                    break;

                default:

                    isPrefix = false;

                    break;
            }

            if (!isPrefix)
            {
                break;
            }

            rex = 0;

            offset++;
        }

        if (code.Length - offset < 2 || code[index: offset] != 0x0F)
        {
            return null;
        }

        var opcode = code[index: offset + 1];

        if (opcode == 0x0B)
        {
            return new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Ud2,
                Length: offset + 2);
        }

        if (code.Length - offset < 3)
        {
            return null;
        }

        var modRm = code[index: offset + 2];
        var mode = modRm >> 6;
        var register = (modRm >> 3) & 7;
        var operand = modRm & 7;

        if (opcode == 0x01)
        {
            return DecodeSystemInstruction(
                code: code,
                offset: offset,
                opcode: modRm);
        }

        if (opcode is 0x78 or 0x79 && mode == 3 && (repeat == 0xF2 || (repeat == 0 && operandSize)))
        {
            return DecodeSse4A(
                code: code,
                offset: offset,
                opcode: opcode,
                insert: repeat == 0xF2,
                register: register,
                operand: operand,
                rex: rex);
        }

        if (opcode == 0xAE && operandSize && register == 6 && mode != 3)
        {
            var length = GetModRmLength(code: code[(offset + 2)..]);

            if (length.HasValue)
            {
                return new ConsoleInstruction(
                    Kind: ConsoleInstructionKind.Clwb,
                    Length: offset + 2 + length.Value);
            }

            return null;
        }

        if (opcode == 0xC7 && hasF3 && register == 7 && mode == 3)
        {
            var destination = operand | ((rex & 1) << 3);

            return new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Rdpid,
                Length: offset + 3,
                Destination: destination);
        }

        return null;
    }

    private static ConsoleInstruction? DecodeSystemInstruction(
        ReadOnlySpan<byte> code,
        int offset,
        byte opcode)
    {
        switch (opcode)
        {
            case 0xFC:

                if (code.Length - offset >= 12
                    && !code[..offset]
                        .Contains(value: (byte)0x67)
                    && code[index: offset + 3] == 0x48
                    && code[index: offset + 4] == 0x83
                    && code[index: offset + 5] == 0xC0
                    && code[index: offset + 6] == 0x40
                    && code[index: offset + 7] is 0x48 or 0x4C
                    && code[index: offset + 8] == 0x39
                    && (code[index: offset + 9] & 0xC7) == 0xC0
                    && code[index: offset + 10] == 0x72
                    && code[index: offset + 11] == 0xF4)
                {
                    var endRegister = ((code[index: offset + 9] >> 3) & 7)
                        | (code[index: offset + 7] == 0x4C
                            ? 8
                            : 0);

                    return new ConsoleInstruction(
                        Kind: ConsoleInstructionKind.ClzeroLoop,
                        Length: offset + 12,
                        Destination: endRegister);
                }

                return new ConsoleInstruction(
                    Kind: ConsoleInstructionKind.Clzero,
                    Length: offset + 3);

            case 0xFD:

                return new ConsoleInstruction(
                    Kind: ConsoleInstructionKind.Rdpru,
                    Length: offset + 3);

            case 0xFA:

                return new ConsoleInstruction(
                    Kind: ConsoleInstructionKind.Monitorx,
                    Length: offset + 3);

            case 0xFB:

                return new ConsoleInstruction(
                    Kind: ConsoleInstructionKind.Mwaitx,
                    Length: offset + 3);

            default:

                return null;
        }
    }

    private static ConsoleInstruction? DecodeSse4A(
        ReadOnlySpan<byte> code,
        int offset,
        byte opcode,
        bool insert,
        int register,
        int operand,
        int rex)
    {
        var extendedRegister = register | ((rex & 4) << 1);
        var extendedOperand = operand | ((rex & 1) << 3);
        var immediate = opcode == 0x78;

        if (immediate && code.Length - offset < 5)
        {
            return null;
        }

        var length = offset
            + (immediate
                ? 5
                : 3);

        var fieldLength = immediate
            ? code[index: offset + 3]
            : (byte)0;

        var fieldIndex = immediate
            ? code[index: offset + 4]
            : (byte)0;

        if (insert)
        {
            return new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Insertq,
                Length: length,
                Destination: extendedRegister,
                Source: extendedOperand,
                RegisterField: !immediate,
                FieldLength: fieldLength,
                FieldIndex: fieldIndex);
        }

        if (immediate)
        {
            if (register != 0)
            {
                return null;
            }

            return new ConsoleInstruction(
                Kind: ConsoleInstructionKind.Extrq,
                Length: length,
                Destination: extendedOperand,
                Source: null,
                RegisterField: false,
                FieldLength: fieldLength,
                FieldIndex: fieldIndex);
        }

        return new ConsoleInstruction(
            Kind: ConsoleInstructionKind.Extrq,
            Length: length,
            Destination: extendedRegister,
            Source: extendedOperand);
    }

    private static int? GetModRmLength(
        ReadOnlySpan<byte> code)
    {
        if (code.IsEmpty)
        {
            return null;
        }

        var mode = code[index: 0] >> 6;
        var operand = code[index: 0] & 7;

        if (mode == 3)
        {
            return 1;
        }

        var length = 1;
        var baseRegister = operand;

        if (operand == 4)
        {
            if (code.Length < 2)
            {
                return null;
            }

            baseRegister = code[index: 1] & 7;

            length++;
        }

        length += mode switch
        {
            0 when baseRegister == 5 => 4,
            0 => 0,
            1 => 1,
            var _ => 4
        };

        return code.Length >= length
            ? length
            : null;
    }

    private static int GetFieldLength(
        byte length)
    {
        var bits = length & 63;

        return bits == 0
            ? 64
            : bits;
    }
}
