// /*
//  * @file Rdna2ScalarCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Scalar\Rdna2ScalarCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Text;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar.Models;

namespace IraRationis.Shaders.Scalar;

// A deliberately strict first compiler slice. Unsupported instructions are refused,
// never treated as NOPs. No shader stage/resource/wave semantics are implied.
public static class Rdna2ScalarCompiler
{
    public static IReadOnlyList<ScalarInstruction> Decode(
        ReadOnlySpan<byte> code)
    {
        if (code.IsEmpty || (code.Length & 3) != 0)
        {
            throw new InvalidDataException(message: "Invalid RDNA2 instruction stream length.");
        }

        var result = new List<ScalarInstruction>();

        if (!Rdna2EntryPrelude.TrySkip(
                code: code,
                offset: out var byteOffset))
        {
            throw new InvalidDataException(message: "Invalid or truncated RDNA2 entry prelude.");
        }

        while (byteOffset < code.Length)
        {
            var offset = byteOffset;

            var word = Next(
                code: code,
                byteOffset: ref byteOffset);

            var destination = (int)((word >> 16) & 0x7f);

            if ((word & 0xff800000) == 0xbf800000)
            {
                var operationCode = (word >> 16) & 0x7f;

                switch (operationCode)
                {
                    case 1:

                        result.Add(
                            item: new ScalarInstruction(
                                Offset: offset,
                                Operation: ScalarOperation.End,
                                Destination: 0,
                                Left: default(ScalarOperand),
                                Right: default(ScalarOperand)));

                        return result; // unreachable trailing words are not decoded.

                    case 0:

                        result.Add(
                            item: new ScalarInstruction(
                                Offset: offset,
                                Operation: ScalarOperation.Nop,
                                Destination: 0,
                                Left: default(ScalarOperand),
                                Right: default(ScalarOperand)));

                        continue;

                    default:

                        throw Unsupported(
                            offset: offset,
                            word: word);
                }
            }

            if (destination > 101)
            {
                throw Unsupported(
                    offset: offset,
                    word: word);
            }

            if ((word & 0xff800000) == 0xbe800000 && ((word >> 8) & 0xff) == 3)
            {
                var source = word & 0xff;

                var literal = source == 255
                    ? Next(
                        code: code,
                        byteOffset: ref byteOffset)
                    : 0;

                result.Add(
                    item: new ScalarInstruction(
                        Offset: offset,
                        Operation: ScalarOperation.Move,
                        Destination: destination,
                        Left: Operand(
                            raw: source,
                            literal: literal,
                            offset: offset),
                        Right: default(ScalarOperand)));
            }
            else if ((word & 0xf0000000) == 0xb0000000 && ((word >> 23) & 0x1f) == 0)
            {
                result.Add(
                    item: new ScalarInstruction(
                        Offset: offset,
                        Operation: ScalarOperation.Move,
                        Destination: destination,
                        Left: new ScalarOperand(
                            IsRegister: false,
                            Value: unchecked((uint)(short)word)),
                        Right: default(ScalarOperand)));
            }
            else if ((word & 0xc0000000) == 0x80000000 && (word & 0xf0000000) != 0xb0000000)
            {
                var operationCode = ((word >> 23) & 0x7f) switch
                {
                    0 => ScalarOperation.Add,
                    1 => ScalarOperation.Subtract,
                    0x0e => ScalarOperation.And,
                    0x10 => ScalarOperation.Or,
                    0x12 => ScalarOperation.Xor,
                    var _ => throw Unsupported(
                        offset: offset,
                        word: word)
                };

                var left = word & 0xff;
                var right = (word >> 8) & 0xff;

                var literal = left == 255 || right == 255
                    ? Next(
                        code: code,
                        byteOffset: ref byteOffset)
                    : 0;

                result.Add(
                    item: new ScalarInstruction(
                        Offset: offset,
                        Operation: operationCode,
                        Destination: destination,
                        Left: Operand(
                            raw: left,
                            literal: literal,
                            offset: offset),
                        Right: Operand(
                            raw: right,
                            literal: literal,
                            offset: offset)));
            }
            else
            {
                throw Unsupported(
                    offset: offset,
                    word: word);
            }
        }

        throw new InvalidDataException(message: "RDNA2 scalar stream has no endpgm.");
    }

    private static uint Next(
        ReadOnlySpan<byte> code,
        ref int byteOffset)
    {
        if (byteOffset > code.Length - 4)
        {
            throw new InvalidDataException(message: $"Truncated RDNA2 literal at 0x{byteOffset:X}.");
        }

        var word = BinaryPrimitives.ReadUInt32LittleEndian(
            source: code.Slice(
                start: byteOffset,
                length: 4));

        byteOffset += 4;

        return word;
    }

    private static ScalarOperand Operand(
        uint raw,
        uint literal,
        int offset)
    {
        return raw switch
        {
            <= 101 => new ScalarOperand(
                IsRegister: true,
                Value: raw),
            >= 128 and <= 192 => new ScalarOperand(
                IsRegister: false,
                Value: raw - 128),
            >= 193 and <= 208 => new ScalarOperand(
                IsRegister: false,
                Value: unchecked(0U - (raw - 192))),
            255 => new ScalarOperand(
                IsRegister: false,
                Value: literal),
            var _ => throw new NotSupportedException(
                message: $"RDNA2 scalar operand {raw} at 0x{offset:X} is unsupported.")
        };
    }

    private static NotSupportedException Unsupported(
        int offset,
        uint word)
    {
        return new NotSupportedException(message: $"RDNA2 instruction 0x{word:X8} at 0x{offset:X} is unsupported.");
    }

    private static string Expression(
        ScalarOperand operand)
    {
        return operand.IsRegister
            ? $"s[{operand.Value}]"
            : $"0x{operand.Value:X8}u";
    }

    // Diagnostic HLSL: one thread, initialized scalar registers, output registers + SCC.
    // This is a differential-test kernel, NOT a host replacement for a guest shader.
    public static string LowerDiagnostic(
        ReadOnlySpan<byte> code)
    {
        var instructions = Decode(code: code);

        var source = new StringBuilder(
            value: $"StructuredBuffer<uint> Input : register(t0);\n"
            + $"RWStructuredBuffer<uint> Output : register(u0);\n"
            + $"[numthreads(1,1,1)]\n"
            + $"void main()\n"
            + $"{{"
            + $"\n    "
            + $"uint s[102];\n    "
            + $"[unroll] for (uint i = 0; i < 102; ++i) {{ s[i] = Input[i]; }}\n    "
            + $"uint scc = Input[102];\n");

        foreach (var instruction in instructions)
        {
            if (instruction.Operation is ScalarOperation.Nop or ScalarOperation.End)
            {
                continue;
            }

            var leftExpression = Expression(operand: instruction.Left);
            var rightExpression = Expression(operand: instruction.Right);
            var d = instruction.Destination;

            if (instruction.Operation == ScalarOperation.Move)
            {
                source.AppendLine(handler: $"    s[{d}] = {leftExpression};");

                continue;
            }

            var operatorText = instruction.Operation switch
            {
                ScalarOperation.Add => "+",
                ScalarOperation.Subtract => "-",
                ScalarOperation.And => "&",
                ScalarOperation.Or => "|",
                ScalarOperation.Xor => "^",
                ScalarOperation.Nop => "nop", // Or ";" / "" (empty string) if you omit no-ops in output
                ScalarOperation.End => "return", // Or "exit" / "end" to represent shader termination
                ScalarOperation.Move => "=",
                var _ => throw new InvalidOperationException(message: "Unsupported scalar IR.")
            };

            source.AppendLine(
                handler: $"    {{ uint a = {leftExpression}; uint b = {rightExpression}; uint r = a {operatorText} b;");

            var condition = instruction.Operation switch
            {
                ScalarOperation.Add => "r < a",
                ScalarOperation.Subtract => "a < b",
                var _ => "r != 0"
            };

            source.AppendLine(handler: $"      scc = ({condition}) ? 1u : 0u; s[{d}] = r; }}");
        }

        source.AppendLine(
            value:
            "    [unroll] for (uint outputIndex = 0; outputIndex < 102; ++outputIndex) { Output[outputIndex] = s[outputIndex]; }\n    Output[102] = scc;\n}");

        return source.ToString();
    }
}
