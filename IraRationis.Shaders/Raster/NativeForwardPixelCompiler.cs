// SPDX-License-Identifier: GPL-3.0-or-later
// Independently authored restricted forward EXEC-region lowering. GFX1030 encoding
// cross-checked against LLVM 19 AMDGPU disassembly; no upstream implementation copied.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Raster;

public static partial class NativeStraightLinePixelCompiler
{
    // Only full entry EXEC -> CMPX -> ANDN2 -> forward EXECZ -> restore is admitted.
    // No cross-lane effects, memory effects, nested masks, loops or scalar live-out merges.
    public static string LowerForwardBranches(ReadOnlySpan<byte> code, int registerCount)
    {
        if (registerCount is < 3 or > RegisterCount || code.Length > MaximumCodeBytes ||
            !Rdna2EntryPrelude.TrySkip(code, out var pc))
        {
            throw new InvalidDataException("Invalid forward pixel code extent.");
        }

        var state = new ForwardPixelState(registerCount);
        Expect(code, ref pc, 0xBEFC030AU);
        Expect(code, ref pc, 0xBE8203FFU);
        state.Scalars[2] = Take(code, ref pc);
        Expect(code, ref pc, 0xC8080100U);
        Expect(code, ref pc, 0xC8000000U);
        Expect(code, ref pc, 0xBE80047EU);
        state.SaveExec();
        Expect(code, ref pc, 0xC8090101U);
        Expect(code, ref pc, 0xC8010001U);
        state.Write(2, "asuint(uv.y)");
        state.Write(0, "asuint(uv.x)");
        var exported = false;

        while (pc < code.Length)
        {
            var offset = pc;
            var word = Take(code, ref pc);

            if (word == 0xBF810000U)
            {
                if (!exported || state.Phase != 0 || state.Saved)
                {
                    throw Refuse(offset, word, "missing export or open EXEC region");
                }

                while (pc < code.Length)
                {
                    Expect(code, ref pc, 0xBF9F0000U);
                }

                state.Source.AppendLine("}");

                return state.Source.ToString();
            }

            if (exported || (state.Phase == 2 && offset >= state.RestoreOffset && word != 0xBEFE0400U))
            {
                throw Refuse(offset, word, "unexpected instruction after export or at EXEC join");
            }

            if (word == 0xBF800000U)
            {
                continue;
            }

            if (word == 0xBE80047EU)
            {
                state.SaveExec();

                continue;
            }

            if (word == 0x8AFE7E00U)
            {
                state.Else();
                var branch = Take(code, ref pc);
                // SOPP SIMM16 is a signed displacement in DWORDs, not the full opcode word.
                var displacement = unchecked((short)(branch & 0xFFFFU));

                if ((branch & 0xFFFF0000U) != 0xBF880000U || displacement <= 0)
                {
                    throw Refuse(offset, branch, "expected forward EXECZ branch");
                }

                state.RestoreOffset = checked(pc + 4 * displacement);

                if (state.RestoreOffset > code.Length - 4 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(code[state.RestoreOffset..]) != 0xBEFE0400U)
                {
                    throw Refuse(offset, branch, "EXECZ must target restore");
                }

                continue;
            }

            if (word == 0xBEFE0400U)
            {
                if (state.Phase != 2 || state.RestoreOffset != offset)
                {
                    throw Refuse(offset, word, "unexpected EXEC restore");
                }

                state.Join();

                continue;
            }

            if ((word & 0xFF80FFFFU) == 0xBE8003FFU)
            {
                var destination = (int)((word >> 16) & 127);

                if (destination >= state.Scalars.Length || (state.Saved && destination < 2))
                {
                    throw Refuse(offset, word, "scalar move clobbers saved EXEC or unsupported register");
                }

                state.Scalars[destination] = Take(code, ref pc);

                continue;
            }

            if (word == 0xF8001C03U)
            {
                var sources = Take(code, ref pc);
                var register = (int)(sources & 255);

                if (sources != (uint)(register | (register << 8)) || !state.IsPacked(register) || state.Saved)
                {
                    throw Refuse(offset, word, "unsupported RG compressed export");
                }

                var a = state.Read(register);
                state.Source.AppendLine($"return float2(f16tof32({a} & 65535u), f16tof32({a} >> 16));");
                exported = true;

                continue;
            }

            if ((word & 0xFE000000U) == 0x7C000000U)
            {
                var opcode = (word >> 17) & 255;
                var selector = (int)(word & 511);
                var a = state.Float(selector, selector == 255 ? Take(code, ref pc) : 0U);
                var b = $"asfloat({state.Read((int)((word >> 9) & 255))})";
                var condition = opcode switch
                {
                    3 => $"({a} <= {b})",
                    9 => $"!({a} >= {b})",
                    12 => $"!({a} <= {b})",
                    20 => $"({a} > {b})",
                    _ => throw Refuse(offset, word, "VOPC opcode")
                };

                if (opcode == 20)
                {
                    state.Begin(condition);
                }
                else
                {
                    state.Source.AppendLine($"predicate = {condition};");
                    state.PredicateDefined = true;
                }

                continue;
            }

            if ((word & 0xFC000000U) == 0xD4000000U)
            {
                var opcode = (word >> 16) & 0x3FF;
                var modifiers = (word >> 8) & 255;
                var operands = Take(code, ref pc);

                if ((operands & 0x18000000U) != 0 || (modifiers & 0x78U) != 0 ||
                    ((modifiers & 128U) != 0 && opcode != 0x110))
                {
                    throw Refuse(offset, word, "unsupported VOP3 modifier");
                }

                var sa = (int)(operands & 511);
                var sb = (int)((operands >> 9) & 511);
                var sc = (int)((operands >> 18) & 511);
                var literal = sa == 255 || sb == 255 || sc == 255 ? Take(code, ref pc) : 0U;

                string F(int selector, int index)
                {
                    var value = state.Float(selector, literal);

                    if ((modifiers & (1U << index)) != 0)
                    {
                        value = $"abs({value})";
                    }

                    if ((operands & (1U << (29 + index))) != 0)
                    {
                        value = $"-({value})";
                    }

                    return value;
                }

                var a = F(sa, 0);
                var b = F(sb, 1);
                var expression = opcode switch
                {
                    0x14B => $"mad({a}, {b}, {F(sc, 2)})",
                    0x157 => $"max(min({a}, {b}), min(max({a}, {b}), {F(sc, 2)}))",
                    0x104 when sc == 0 && (modifiers & 4U) == 0 && (operands & 0x80000000U) == 0 => $"({a} - {b})",
                    0x110 when sc == 0 && (modifiers & 4U) == 0 && (operands & 0x80000000U) == 0 =>
                        (modifiers & 128U) != 0 ? $"saturate(max({a}, {b}))" : $"max({a}, {b})",
                    0x101 when sc == 106 && (modifiers & 4U) == 0 && (operands & 0x80000000U) == 0 =>
                        $"({state.Predicate()} ? {b} : {a})",
                    _ => throw Refuse(offset, word, "VOP3 opcode or operand fields")
                };
                state.Write((int)(word & 255), $"asuint({expression})");

                continue;
            }

            if ((word & 0xFE000000U) == 0x7E000000U)
            {
                var opcode = (word >> 9) & 255;
                var selector = (int)(word & 511);
                var a = state.Float(selector, selector == 255 ? Take(code, ref pc) : 0U);
                var expression = opcode switch
                {
                    0x25 => $"exp2({a})",
                    0x27 => $"log2({a})",
                    0x2A => $"rcp({a})",
                    0x2E => $"rsqrt({a})",
                    0x33 => $"sqrt({a})",
                    _ => throw Refuse(offset, word, "forward VOP1 opcode")
                };
                state.Write((int)((word >> 17) & 255), $"asuint({expression})");

                continue;
            }

            if ((word & 0x80000000U) == 0)
            {
                var opcode = word >> 25;
                var destination = (int)((word >> 17) & 255);
                var selector = (int)(word & 511);
                var literal = selector == 255 || opcode == 0x2D ? Take(code, ref pc) : 0U;

                if (opcode == 0x2D && selector == 255)
                {
                    throw Refuse(offset, word, "FMAAK literal source ambiguity");
                }

                var aBits = state.Operand(selector, literal);
                var bBits = state.Read((int)((word >> 9) & 255));
                var a = $"asfloat({aBits})";
                var b = $"asfloat({bBits})";
                var expression = opcode switch
                {
                    1 => $"({state.Predicate()} ? {bBits} : {aBits})",
                    3 => $"asuint({a} + {b})",
                    4 => $"asuint({a} - {b})",
                    7 => $"asuint(LegacyMul({a}, {b}))",
                    8 => $"asuint({a} * {b})",
                    15 => $"asuint(min({a}, {b}))",
                    16 => $"asuint(max({a}, {b}))",
                    0x2B => $"asuint(mad({a}, {b}, asfloat({state.Read(destination)})))",
                    0x2D => $"asuint(mad({a}, {b}, asfloat(0x{literal:X8}u)))",
                    0x2F => $"(HalfRtzBits({a}) | (HalfRtzBits({b}) << 16))",
                    _ => throw Refuse(offset, word, "forward VOP2 opcode")
                };
                state.Write(destination, expression, opcode == 0x2F);

                continue;
            }

            throw Refuse(offset, word, "unsupported forward pixel instruction");
        }

        throw new InvalidDataException("Forward pixel program has no S_ENDPGM.");
    }

    private sealed class ForwardPixelState
    {
        public readonly StringBuilder Source = new(8192);
        public int Phase;
        public bool PredicateDefined;
        public int RestoreOffset;
        public bool Saved;
        public uint?[] Scalars = new uint?[13];
        private bool[] _defined;
        private bool[]? _entryDefined, _entryPacked, _trueDefined, _truePacked;
        private bool _entryPredicate;
        private uint?[]? _entryScalars, _trueScalars;
        private bool[] _packed;

        public ForwardPixelState(int count)
        {
            _defined = new bool[count];
            _packed = new bool[count];
            Source.AppendLine(Helpers);
            Source.AppendLine("float2 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0 {");
            Source.AppendLine("bool predicate = false;");

            for (var i = 0; i < count; i++)
            {
                Source.AppendLine($"uint r{i} = 0u;");
            }
        }

        public void SaveExec()
        {
            if (Saved || Phase != 0)
            {
                throw new NotSupportedException("Nested EXEC save.");
            }

            Saved = true;
            Scalars[0] = Scalars[1] = null;
        }

        public void Begin(string condition)
        {
            if (!Saved || Phase != 0)
            {
                throw new NotSupportedException("CMPX without unique EXEC save.");
            }

            _entryDefined = (bool[])_defined.Clone();
            _entryPacked = (bool[])_packed.Clone();
            _entryScalars = (uint?[])Scalars.Clone();
            _entryPredicate = PredicateDefined;
            Source.AppendLine($"[branch] if ({condition}) {{");
            Phase = 1;
        }

        public void Else()
        {
            if (Phase != 1)
            {
                throw new NotSupportedException("EXEC complement outside CMPX region.");
            }

            _trueDefined = _defined;
            _truePacked = _packed;
            _trueScalars = Scalars;
            _defined = _entryDefined!;
            _packed = _entryPacked!;
            Scalars = _entryScalars!;
            PredicateDefined = _entryPredicate;
            Source.AppendLine("} else {");
            Phase = 2;
        }

        public void Join()
        {
            for (var i = 0; i < _defined.Length; i++)
            {
                _defined[i] &= _trueDefined![i];
                _packed[i] &= _truePacked![i];
            }

            for (var i = 0; i < Scalars.Length; i++)
            {
                if (Scalars[i] != _trueScalars![i])
                {
                    Scalars[i] = null;
                }
            }

            // VCC is wave-wide. Do not permit a predicate to escape a divergent region.
            PredicateDefined = false;
            Source.AppendLine("}");
            Phase = 0;
            Saved = false;
        }

        public string Predicate()
        {
            return PredicateDefined ? "predicate" : throw new NotSupportedException("Undefined VCC predicate.");
        }

        public string Read(int register)
        {
            if ((uint)register >= (uint)_defined.Length || !_defined[register])
            {
                throw new NotSupportedException($"Undefined forward VGPR {register}.");
            }

            return "r" + register.ToString(CultureInfo.InvariantCulture);
        }

        public bool IsPacked(int register)
        {
            return (uint)register < (uint)_packed.Length && _defined[register] && _packed[register];
        }

        public void Write(int register, string expression, bool packed = false)
        {
            if ((uint)register >= (uint)_defined.Length)
            {
                throw new NotSupportedException("Forward VGPR out of range.");
            }

            _defined[register] = true;
            _packed[register] = packed;
            Source.AppendLine($"r{register} = {expression};");
        }

        public string Operand(int selector, uint literal)
        {
            if (selector >= 256)
            {
                return Read(selector - 256);
            }

            if (selector < 128)
            {
                if (selector >= Scalars.Length || Scalars[selector] is not { } scalar)
                {
                    throw new NotSupportedException($"Undefined scalar operand {selector}.");
                }

                return $"0x{scalar:X8}u";
            }

            return NativeStraightLinePixelCompiler.Operand(ReadOnlySpan<int>.Empty, selector, literal, 0, 0);
        }

        public string Float(int selector, uint literal)
        {
            return $"asfloat({Operand(selector, literal)})";
        }
    }
}
