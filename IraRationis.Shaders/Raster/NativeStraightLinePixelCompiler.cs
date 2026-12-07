// /*
//  * @file NativeStraightLinePixelCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\NativeStraightLinePixelCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Raster;

// Experimental, deliberately restricted native arithmetic lowering. No title shader
// identity selects an equation. The interface and hardware metadata are separately gated.
public static partial class NativeStraightLinePixelCompiler
{
    private const int MaximumCodeBytes = 16384;

    private const int RegisterCount = 256;

    private const int MaximumCachedPrograms = 256;

    private const string InputContract = "266C45A4E8166DE10AFA50D9F757063AC41506C9F8D34998301507DCB7652F1B";

    private const string OutputContract = "9A65CD58506B46274C45F4E9BBD444EA8099319E84AAAED168C1F6F6085E1A6E";

    private const string StageContract = "3B8DFF98D0F734EB23B5D350F6A273D035C830B3DE16D22F9896399B9913E299";

    private const string RgOutputContract = "33A41C95E0E60262DF996D7A9B7B55C85D5AF286863B3D8ADAD920610BB88147";

    private const string RgStageContract = "C9C36E8D4BB10EF9F34176C1E6982F4886E4CEB8984C696F4C300B73DCB3F965";

    private const string Helpers = """
                                   float LegacyMul(float a, float b)
                                   {
                                       return (a == 0.0f || b == 0.0f) ? 0.0f : a * b;
                                   }
                                   uint HalfRtzBits(float value)
                                   {
                                       uint bits = asuint(value);
                                       uint sign = (bits >> 16) & 0x8000u;
                                       uint exponent = (bits >> 23) & 255u;
                                       uint mantissa = bits & 0x7fffffu;

                                       // All intermediate expressions are defined for every FP32 bit pattern,
                                       // including when FXC speculatively evaluates an unselected path.
                                       uint normalExponent = min(max(exponent, 113u), 142u) - 112u;
                                       uint normal = (normalExponent << 10) | (mantissa >> 13);
                                       uint shift = 126u - min(max(exponent, 103u), 112u);
                                       uint subnormal = (mantissa | 0x800000u) >> shift;
                                       uint special = 0x7c00u | (mantissa == 0u ? 0u : ((mantissa >> 13) | 0x200u));

                                       uint magnitude = 0u;
                                       magnitude = exponent >= 103u ? subnormal : magnitude;
                                       magnitude = exponent >= 113u ? normal : magnitude;
                                       magnitude = exponent >= 143u ? 0x7bffu : magnitude;
                                       magnitude = exponent == 255u ? special : magnitude;

                                       return sign | magnitude;
                                   }
                                   """;

    private static readonly Lock Gate = new();

    private static readonly Dictionary<string, LightingLookupProgram?> Cache = new(comparer: StringComparer.Ordinal);

    public static LightingLookupProgram? FindOrTranslate(
        string identity,
        ReadOnlyMemory<byte> containerBytes)
    {
        // Enable only for isolated numerical/GPU validation until the original pass is verified.
        if (Environment.GetEnvironmentVariable(variable: "IRX_ENABLE_EXPERIMENTAL_NATIVE_PIXEL_LOWERING") != "1")
        {
            return null;
        }

        lock (Gate)
        {
            if (Cache.TryGetValue(
                    key: identity,
                    value: out var cached))
            {
                return cached;
            }
        }

        // Reject other stages/interfaces before native extraction or cache admission.
        // In particular, an archive scan cannot evict or crowd out the applicable programs.
        LightingLookupProgram? result = null;
        var admitted = false;

        try
        {
            var container = ShaderContainer.Parse(memory: containerBytes);
            var input = container.Part(fourCc: "ISG1");
            var output = container.Part(fourCc: "OSG1");

            if (input is null
                || output is null
                || !Matches(
                    data: input.Data.Span,
                    expected: InputContract))
            {
                return null;
            }

            var rgb = Matches(
                data: output.Data.Span,
                expected: OutputContract);

            var rg = Matches(
                data: output.Data.Span,
                expected: RgOutputContract);

            if (!rgb && !rg)
            {
                return null;
            }

            if (!string.Equals(
                    a: identity,
                    b: Convert.ToHexString(inArray: SHA256.HashData(source: containerBytes.Span)),
                    comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(message: "Native pixel identity mismatch.");
            }

            admitted = true;
            var programs = NativeProgramReader.Read(container: container);

            if (programs.Count != 1)
            {
                throw new NotSupportedException(message: "Native pixel stage count not admitted.");
            }

            var program = programs[index: 0];

            if (program.Stage != NativeShaderStage.Pixel
                || !program.Wave64
                || program.LocalBytes != 0
                || program.UsedResources.Length != 0
                || !Matches(
                    data: program.StageMetadata,
                    expected: rgb
                        ? StageContract
                        : RgStageContract))
            {
                throw new NotSupportedException(
                    message: "Native pixel hardware metadata or resource interface not admitted.");
            }

            using var operation = ShaderWork.Begin(
                operation: "native-pixel-lowering",
                identity: identity,
                profile: "ps_5_1",
                workload: program.Code.Length);

            var source = rgb
                ? Lower(code: program.Code)
                : LowerForwardBranches(
                    code: program.Code,
                    registerCount: checked((int)program.VectorRegisters));

            result = new LightingLookupProgram(
                Hash: identity,
                Name: rgb
                    ? "Native arithmetic RGB (experimental)"
                    : "Native forward EXEC RG (experimental)",
                PixelSource: source,
                ColorChannels: rgb
                    ? 3
                    : 2);

            operation?.Complete();

            Console.Error.WriteLine(
                value:
                $"[graphics] native pixel arithmetic lowered {identity}; codeBytes={program.Code.Length}; GPU validation required.");
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or NotSupportedException
                                              or EndOfStreamException)
        {
            if (admitted)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] native pixel arithmetic refused {identity}: {exception.Message}");
            }
        }

        if (admitted)
        {
            lock (Gate)
            {
                if (Cache.TryGetValue(
                        key: identity,
                        value: out var existing))
                {
                    return existing;
                }

                if (Cache.Count < MaximumCachedPrograms)
                {
                    Cache.Add(
                        key: identity,
                        value: result);
                }
            }
        }

        return result;
    }

    private static bool Matches(
        ReadOnlySpan<byte> data,
        string expected)
    {
        return Convert.ToHexString(inArray: SHA256.HashData(source: data)) == expected;
    }

    // All register values are represented as bits. Each definition receives a new SSA name.
    // The stage adapter must establish the interpolation contract before calling this method.
    public static string Lower(
        ReadOnlySpan<byte> code)
    {
        if (code.Length > MaximumCodeBytes
            || !Rdna2EntryPrelude.TrySkip(
                code: code,
                offset: out var pc))
        {
            throw new InvalidDataException(message: "Native pixel executable extent/prelude invalid.");
        }

        // Admit the known M0/P1/P2 interpolation contract only; arbitrary interpolation,
        // scalar reads and stage metadata are not implemented by this arithmetic backend.
        Expect(
            code: code,
            pc: ref pc,
            expected: 0xBEFC030AU);

        Expect(
            code: code,
            pc: ref pc,
            expected: 0xC8080100U);

        Expect(
            code: code,
            pc: ref pc,
            expected: 0xC8000000U);

        Expect(
            code: code,
            pc: ref pc,
            expected: 0xC8090101U);

        Expect(
            code: code,
            pc: ref pc,
            expected: 0xC8010001U);

        Span<int> registers = stackalloc int[RegisterCount];
        registers.Fill(value: -1);
        Span<bool> packed = stackalloc bool[RegisterCount];
        packed.Clear();
        var source = new StringBuilder(capacity: 4096);
        source.AppendLine(value: Helpers);
        source.AppendLine(value: "float3 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0 {");
        var next = 0;

        Define(
            source: source,
            registers: registers,
            next: ref next,
            destination: 2,
            expression: "asuint(uv.y)");

        Define(
            source: source,
            registers: registers,
            next: ref next,
            destination: 0,
            expression: "asuint(uv.x)");

        var exported = false;

        while (pc < code.Length)
        {
            var offset = pc;

            var word = Take(
                code: code,
                pc: ref pc);

            if (word == 0xBF810000U)
            {
                if (!exported)
                {
                    throw Refuse(
                        offset: offset,
                        word: word,
                        reason: "missing MRT export");
                }

                while (pc < code.Length)
                {
                    Expect(
                        code: code,
                        pc: ref pc,
                        expected: 0xBF9F0000U);
                }

                source.AppendLine(value: "}");

                return source.ToString();
            }

            if (exported)
            {
                throw Refuse(
                    offset: offset,
                    word: word,
                    reason: "instruction after terminal export");
            }

            if (word == 0xBF800000U)
            {
                continue;
            }

            if (word == 0xF8001C0FU)
            {
                var sources = Take(
                    code: code,
                    pc: ref pc);

                var a = ReadRegister(
                    registers: registers,
                    register: (int)(sources & 255),
                    offset: offset,
                    word: word);

                var b = ReadRegister(
                    registers: registers,
                    register: (int)((sources >> 8) & 255),
                    offset: offset,
                    word: word);

                if (sources >> 16 != 0
                    || !packed[index: (int)(sources & 255)]
                    || !packed[index: (int)((sources >> 8) & 255)])
                {
                    throw Refuse(
                        offset: offset,
                        word: word,
                        reason: "unsupported compressed export source fields or non-packed VGPR");
                }

                source.AppendLine(
                    handler: $"return float3(f16tof32({a} & 65535u), f16tof32({a} >> 16), f16tof32({b} & 65535u));");

                exported = true;

                continue;
            }

            if (TryReadPixelInteger(
                    code: code,
                    offset: offset,
                    word: word,
                    pc: ref pc,
                    registerCount: RegisterCount,
                    forward: false,
                    operation: out var integerOperation))
            {
                var expression = LowerPixelInteger(
                    registers: registers,
                    operation: integerOperation,
                    word: word);

                packed[index: integerOperation.Destination] = false;

                Define(
                    source: source,
                    registers: registers,
                    next: ref next,
                    destination: integerOperation.Destination,
                    expression: expression);

                continue;
            }

            if ((word & 0xFFFFFF00U) == 0xD54B0000U)
            {
                var operands = Take(
                    code: code,
                    pc: ref pc);

                if ((operands & 0x18000000U) != 0)
                {
                    throw Refuse(
                        offset: offset,
                        word: word,
                        reason: "VOP3 output modifier");
                }

                var a = (int)(operands & 511);
                var b = (int)((operands >> 9) & 511);
                var c = (int)((operands >> 18) & 511);

                var literal = a == 255 || b == 255 || c == 255
                    ? Take(
                        code: code,
                        pc: ref pc)
                    : 0U;

                var x = FloatOperand(
                    registers: registers,
                    selector: a,
                    literal: literal,
                    negate: (operands & 0x20000000U) != 0,
                    offset: offset,
                    word: word);

                var y = FloatOperand(
                    registers: registers,
                    selector: b,
                    literal: literal,
                    negate: (operands & 0x40000000U) != 0,
                    offset: offset,
                    word: word);

                var z = FloatOperand(
                    registers: registers,
                    selector: c,
                    literal: literal,
                    negate: (operands & 0x80000000U) != 0,
                    offset: offset,
                    word: word);

                packed[index: (int)(word & 255)] = false;

                Define(
                    source: source,
                    registers: registers,
                    next: ref next,
                    destination: (int)(word & 255),
                    expression: $"asuint(mad({x}, {y}, {z}))");

                continue;
            }

            if ((word & 0xFE000000U) == 0x7E000000U)
            {
                var op = (word >> 9) & 255;
                var src = (int)(word & 511);

                var literal = src == 255
                    ? Take(
                        code: code,
                        pc: ref pc)
                    : 0U;

                var a = Operand(
                    registers: registers,
                    selector: src,
                    literal: literal,
                    offset: offset,
                    word: word);

                var f = $"asfloat({a})";

                var expression = op switch
                {
                    1 => a, // V_MOV_B32
                    5 => $"asuint((float)asint({a}))", // V_CVT_F32_I32
                    8 => $"asuint((int){f})", // V_CVT_I32_F32; admitted finite, bounded input contract
                    0x21 => $"asuint(trunc({f}))",
                    0x23 => $"asuint(round({f}))",
                    0x25 => $"asuint(exp2({f}))",
                    0x36 => $"asuint(cos({f} * asfloat(0x40C90FDBu)))", // native cosine uses turns
                    var _ => throw Refuse(
                        offset: offset,
                        word: word,
                        reason: "VOP1 opcode")
                };

                var destination = (int)((word >> 17) & 255);
                packed[index: destination] = op == 1 && src >= 256 && packed[index: src - 256];

                Define(
                    source: source,
                    registers: registers,
                    next: ref next,
                    destination: destination,
                    expression: expression);

                continue;
            }

            if ((word & 0x80000000U) == 0)
            {
                var op = word >> 25;
                var dest = (int)((word >> 17) & 255);
                var src = (int)(word & 511);

                var literal = src == 255
                    ? Take(
                        code: code,
                        pc: ref pc)
                    : 0U;

                var a = Operand(
                    registers: registers,
                    selector: src,
                    literal: literal,
                    offset: offset,
                    word: word);

                var b = ReadRegister(
                    registers: registers,
                    register: (int)((word >> 9) & 255),
                    offset: offset,
                    word: word);

                var x = $"asfloat({a})";
                var y = $"asfloat({b})";

                var expression = op switch
                {
                    7 => $"asuint(LegacyMul({x}, {y}))",
                    0x25 => $"({a} + {b})",
                    0x2B =>
                        $"asuint(mad({x}, {y}, asfloat({ReadRegister(registers: registers, register: dest, offset: offset, word: word)})))",
                    0x2F => $"(HalfRtzBits({x}) | (HalfRtzBits({y}) << 16))",
                    var _ => throw Refuse(
                        offset: offset,
                        word: word,
                        reason: "VOP2 opcode")
                };

                packed[index: dest] = op == 0x2F;

                Define(
                    source: source,
                    registers: registers,
                    next: ref next,
                    destination: dest,
                    expression: expression);

                continue;
            }

            throw Refuse(
                offset: offset,
                word: word,
                reason: "unsupported instruction");
        }

        throw new InvalidDataException(message: "Native pixel program has no S_ENDPGM.");
    }

    private static string FloatOperand(
        ReadOnlySpan<int> registers,
        int selector,
        uint literal,
        bool negate,
        int offset,
        uint word)
    {
        var operand = Operand(
            registers: registers,
            selector: selector,
            literal: literal,
            offset: offset,
            word: word);

        return negate
            ? $"-asfloat({operand})"
            : $"asfloat({operand})";
    }

    private static string Operand(
        ReadOnlySpan<int> registers,
        int selector,
        uint literal,
        int offset,
        uint word)
    {
        if (selector >= 256)
        {
            return ReadRegister(
                registers: registers,
                register: selector - 256,
                offset: offset,
                word: word);
        }

        var bits = selector switch
        {
            >= 128 and <= 192 => (uint)(selector - 128),
            >= 193 and <= 208 => unchecked((uint)(192 - selector)),
            240 => 0x3F000000U,
            241 => 0xBF000000U,
            242 => 0x3F800000U,
            243 => 0xBF800000U,
            244 => 0x40000000U,
            245 => 0xC0000000U,
            246 => 0x40800000U,
            247 => 0xC0800000U,
            248 => 0x3E22F983U,
            255 => literal,
            var _ => throw Refuse(
                offset: offset,
                word: word,
                reason: $"operand selector {selector}")
        };

        return $"0x{bits:X8}u";
    }

    private static string ReadRegister(
        ReadOnlySpan<int> registers,
        int register,
        int offset,
        uint word)
    {
        if ((uint)register >= (uint)registers.Length || registers[index: register] < 0)
        {
            throw Refuse(
                offset: offset,
                word: word,
                reason: $"uninitialized VGPR {register}");
        }

        return "r"
            + registers[index: register]
                .ToString(provider: CultureInfo.InvariantCulture);
    }

    private static void Define(
        StringBuilder source,
        Span<int> registers,
        ref int next,
        int destination,
        string expression)
    {
        var id = next++;
        registers[index: destination] = id;

        source
            .Append(value: "uint r")
            .Append(value: id.ToString(provider: CultureInfo.InvariantCulture))
            .Append(value: " = ")
            .Append(value: expression)
            .AppendLine(value: ";");
    }

    private static uint Take(
        ReadOnlySpan<byte> code,
        ref int pc)
    {
        if (pc > code.Length - sizeof(uint))
        {
            throw new InvalidDataException(message: $"Truncated native instruction at 0x{pc:X}.");
        }

        var word = BinaryPrimitives.ReadUInt32LittleEndian(source: code[pc..]);
        pc += sizeof(uint);

        return word;
    }

    private static void Expect(
        ReadOnlySpan<byte> code,
        ref int pc,
        uint expected)
    {
        var offset = pc;

        var actual = Take(
            code: code,
            pc: ref pc);

        if (actual != expected)
        {
            throw Refuse(
                offset: offset,
                word: actual,
                reason: $"expected 0x{expected:X8}");
        }
    }

    private static NotSupportedException Refuse(
        int offset,
        uint word,
        string reason)
    {
        return new NotSupportedException(message: $"Native pixel 0x{offset:X}: 0x{word:X8}; {reason}.");
    }
}
