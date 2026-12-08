// /*
//  * @file NativeShaderProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\NativeShaderProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeShaderProbe.cs
 * @description Verifies native shader extraction, instruction boundaries, and register lowering.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using System.IO.Compression;
using IraRationis.Shaders.Compute.Workgroups;
using IraRationis.Shaders.Native.Models;
using IraRationis.Shaders.Scalar;
using IraRationis.Shaders.Scalar.Models;

namespace IraRationis.Shaders.Native;

public static class NativeShaderProbe
{
    public static void Verify()
    {
        VerifyControlFlow();
        ShaderNextContracts.Verify();
        Lowering.NativeIntegerLaneContracts.Verify();
        NativeBufferWorkgroupContracts.Verify();
        WorkgroupFloatContracts.Verify();
        WorkgroupImageDecoderContracts.Verify();
        WorkgroupImageExecutionContracts.Verify();
        uint[] words = [0xbe800385, 0x80018100, 0xb002fffe, 0x8003ff01, 0x12345678, 0xbf810000];

        var code = new byte[words.Length * 4];

        for (var index = 0; index < words.Length; index++)
        {
            Write32(
                data: code,
                offset: index * 4,
                value: words[index]);
        }

        var decoded = Rdna2ScalarCompiler.Decode(code: code);

        if (decoded.Count != 5
            || decoded[index: 0].Left
            != new ScalarOperand(
                IsRegister: false,
                Value: 5)
            || decoded[index: 1].Operation != ScalarOperation.Add
            || decoded[index: 1].Left
            != new ScalarOperand(
                IsRegister: true,
                Value: 0)
            || decoded[index: 1].Right
            != new ScalarOperand(
                IsRegister: false,
                Value: 1)
            || decoded[index: 2].Left.Value != 0xfffffffe
            || decoded[index: 3].Right.Value != 0x12345678
            || decoded[index: 4].Offset != 20)
        {
            throw new InvalidOperationException(message: "RDNA2 scalar decoding mismatch.");
        }

        var hlsl = Rdna2ScalarCompiler.LowerDiagnostic(code: code);

        if (!hlsl.Contains(
                value: "s[0] = 0x00000005u;",
                comparisonType: StringComparison.Ordinal)
            || !hlsl.Contains(
                value: "r < a",
                comparisonType: StringComparison.Ordinal)
            || !hlsl.Contains(
                value: "Output[102]",
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "RDNA2 scalar HLSL lowering mismatch.");
        }

        var fixture = MakeFixture(code: code);
        var native = NativeProgramReader.ReadPart(part: fixture);

        var threads = native.Count == 1
            ? native[index: 0].Threads
            : null;

        if (native.Count != 1
            || native[index: 0].Stage != NativeShaderStage.Compute
            || native[index: 0].Wave64
            || threads is not [8, 4, 1]
            || !native[index: 0]
                .Code.AsSpan()
                .SequenceEqual(other: code))
        {
            throw new InvalidOperationException(message: "XDAT/XBCH/FSSM extraction mismatch.");
        }

        var bad = new byte[4];

        Write32(
            data: bad,
            offset: 0,
            value: 0xbf820000); // branch, deliberately not implemented

        try
        {
            _ = Rdna2ScalarCompiler.Decode(code: bad);

            throw new InvalidOperationException(message: "Unsupported branch accepted.");
        }
        catch (NotSupportedException)
        {
            // Explicit rejection is part of the supported compiler contract.
            //? Log or Write
        }

        try
        {
            _ = Rdna2ScalarCompiler.Decode(
                code: code.AsSpan(
                    start: 0,
                    length: 16));

            throw new InvalidOperationException(message: "Truncated literal accepted.");
        }
        catch (InvalidDataException)
        {
            //? Log or Write
        }

        try
        {
            _ = NativeProgramReader.ReadPart(
                part: fixture.AsSpan(
                    start: 0,
                    length: fixture.Length - 1));

            throw new InvalidOperationException(message: "Truncated XBCH accepted.");
        }
        catch (InvalidDataException)
        {
            //? Log or Write
        }
    }

    private static void VerifyControlFlow()
    {
        // Conditional skips an ordinary move, both paths merge at the end. An unreachable
        // trailing word is deliberately not a valid instruction.
        uint[] words = [0xbe800385, 0xbf068500, 0xbf850001, 0xbe800386, 0xbf810000, 0xffffffff];
        var code = new byte[words.Length * 4];

        for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            Write32(
                data: code,
                offset: wordIndex * sizeof(uint),
                value: words[wordIndex]);
        }

        var instructions = Gfx10ControlFlow.Decode(code: code);

        if (instructions.Length != 5
            || instructions[2].Target != 16
            || Gfx10ControlFlow.CountBlocks(instructions: instructions) != 3
            || !ScalarFlowCompiler
                .Lower(code: code)
                .Contains(
                    value: "pc=(scc!=0u)?16u:12u",
                    comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "GFX10 reachable control-flow contract failed.");
        }

        // Conditional taken path points into the literal of the fallthrough instruction.
        Write32(
            data: code,
            offset: 0,
            value: 0xbf840001);

        Write32(
            data: code,
            offset: 4,
            value: 0xbe8003ff);

        Write32(
            data: code,
            offset: 8,
            value: 0xbf810000);

        Write32(
            data: code,
            offset: 12,
            value: 0xbf810000);

        try
        {
            _ = Gfx10ControlFlow.Decode(code: code);

            throw new InvalidOperationException(message: "GFX10 branch into literal was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        // RDNA2 vector literal and MIMG with one NSA word. These are boundary checks only.
        Write32(
            data: code,
            offset: 0,
            value: 0x7e0002ff);

        Write32(
            data: code,
            offset: 4,
            value: 0x12345678);

        Write32(
            data: code,
            offset: 8,
            value: 0xf0000002);

        Write32(
            data: code,
            offset: 12,
            value: 0);

        Write32(
            data: code,
            offset: 16,
            value: 0);

        Write32(
            data: code,
            offset: 20,
            value: 0xbf810000);

        instructions = Gfx10ControlFlow.Decode(code: code);

        if (instructions.Length != 3
            || instructions[0].Bytes != 8
            || instructions[1].Bytes != 12
            || instructions[1].Encoding != Gfx10Encoding.Mimg)
        {
            throw new InvalidOperationException(message: "GFX10 variable-width instruction contract failed.");
        }

        try
        {
            _ = ScalarFlowCompiler.Lower(code: code);

            throw new InvalidOperationException(message: "GFX10 vector/memory program was accepted by SALU lowering.");
        }
        catch (NotSupportedException)
        {
        }

        // v_mov_b32 v0, 1; v_add_nc_u32 v1, v0, v0; endpgm.
        Write32(
            data: code,
            offset: 0,
            value: 0x7e000281);

        Write32(
            data: code,
            offset: 4,
            value: 0x4a020100);

        Write32(
            data: code,
            offset: 8,
            value: 0xbf810000);

        var waveSource = WaveRegisterCompiler.Lower(
            code: code.AsSpan(
                start: 0,
                length: 12),
            wave64: true,
            vgprs: 2);

        if (!waveSource.Contains(
                value: "numthreads(64,1,1)",
                comparisonType: StringComparison.Ordinal)
            || !waveSource.Contains(
                value: "if(active)",
                comparisonType: StringComparison.Ordinal)
            || !waveSource.Contains(
                value: "vectorRegisters[1]=((leftOperand)+(rightOperand));",
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "GFX10 wave-register lowering contract failed.");
        }

        Console.WriteLine(
            value: "GFX10 structural decode, branch boundaries and SALU/VALU register-wave lowering contracts passed.");
    }

    internal static byte[] MakeFixture(
        byte[] code)
    {
        const int record = 0x68;
        const int codeAt = record + 0x54 + 0x34;

        var payload = new byte[codeAt + code.Length];

        Write64(
            data: payload,
            offset: 0,
            value: 6);

        foreach (var offset in new[] { 8, 16, 24, 32, 40, 48, 0x48, 0x60 })
        {
            Write64(
                data: payload,
                offset: offset,
                value: 0xDEADBEEFDEADBEEF);
        }

        Write64(
            data: payload,
            offset: 0x60,
            value: record);

        Write64(
            data: payload,
            offset: record,
            value: codeAt);

        Write64(
            data: payload,
            offset: record + 8,
            value: (ulong)code.Length);

        Write32(
            data: payload,
            offset: record + 0x14,
            value: 32);

        Write32(
            data: payload,
            offset: record + 0x50,
            value: 16);

        Write32(
            data: payload,
            offset: record + 0x54 + 0x28,
            value: 8);

        Write32(
            data: payload,
            offset: record + 0x54 + 0x2c,
            value: 4);

        Write32(
            data: payload,
            offset: record + 0x54 + 0x30,
            value: 1);

        code.CopyTo(
            array: payload,
            index: codeAt);

        var raw = new byte[16 + payload.Length];

        "FSSM"u8.CopyTo(destination: raw);

        Write32(
            data: raw,
            offset: 4,
            value: 0x101);

        Write64(
            data: raw,
            offset: 8,
            value: (ulong)payload.Length);

        payload.CopyTo(
            array: raw,
            index: 16);

        using var stream = new MemoryStream();

        using (var zip = new ZLibStream(
                   stream: stream,
                   compressionLevel: CompressionLevel.Fastest,
                   leaveOpen: true))
        {
            zip.Write(buffer: raw);
        }

        var compressed = stream.ToArray();
        var part = new byte[48 + 24 + compressed.Length];

        "XDAT"u8.CopyTo(destination: part.AsSpan(start: 24));

        Write32(
            data: part,
            offset: 28,
            value: 1);

        Write32(
            data: part,
            offset: 32,
            value: 0x24);

        Write32(
            data: part,
            offset: 36,
            value: 0x0d);

        Write32(
            data: part,
            offset: 40,
            value: 48);

        Write32(
            data: part,
            offset: 44,
            value: (uint)(24 + compressed.Length));

        "XBCH"u8.CopyTo(destination: part.AsSpan(start: 48));

        Write32(
            data: part,
            offset: 52,
            value: 3);

        Write64(
            data: part,
            offset: 56,
            value: (ulong)compressed.Length);

        Write64(
            data: part,
            offset: 64,
            value: (ulong)raw.Length);

        compressed.CopyTo(
            array: part,
            index: 72);

        return part;
    }

    private static void Write32(
        byte[] data,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data.AsSpan(
                start: offset,
                length: 4),
            value: value);
    }

    private static void Write64(
        byte[] data,
        int offset,
        ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: data.AsSpan(
                start: offset,
                length: 8),
            value: value);
    }
}
