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
        IraRationis.Shaders.Compute.Workgroups.NativeBufferWorkgroupContracts.Verify();
        IraRationis.Shaders.Compute.Workgroups.WorkgroupFloatContracts.Verify();
        IraRationis.Shaders.Compute.Workgroups.WorkgroupImageDecoderContracts.Verify();
        IraRationis.Shaders.Compute.Workgroups.WorkgroupImageExecutionContracts.Verify();
        uint[] words = [0xbe800385, 0x80018100, 0xb002fffe, 0x8003ff01, 0x12345678, 0xbf810000];

        var code = new byte[words.Length * 4];

        for (var index = 0; index < words.Length; index++)
        {
            Write32(code, index * 4, words[index]);
        }

        var decoded = Rdna2ScalarCompiler.Decode(code);

        if (decoded.Count != 5 || decoded[0].Left != new ScalarOperand(false, 5) ||
            decoded[1].Operation != ScalarOperation.Add || decoded[1].Left != new ScalarOperand(true, 0) ||
            decoded[1].Right != new ScalarOperand(false, 1) || decoded[2].Left.Value != 0xfffffffe ||
            decoded[3].Right.Value != 0x12345678 || decoded[4].Offset != 20)
        {
            throw new InvalidOperationException("RDNA2 scalar decoding mismatch.");
        }

        var hlsl = Rdna2ScalarCompiler.LowerDiagnostic(code);

        if (!hlsl.Contains("s[0] = 0x00000005u;", StringComparison.Ordinal) ||
            !hlsl.Contains("r < a", StringComparison.Ordinal)
            || !hlsl.Contains("Output[102]", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("RDNA2 scalar HLSL lowering mismatch.");
        }

        var fixture = MakeFixture(code);
        var native = NativeProgramReader.ReadPart(fixture);
        var threads = native.Count == 1 ? native[0].Threads : null;

        if (native.Count != 1 || native[0].Stage != NativeShaderStage.Compute || native[0].Wave64 ||
            threads is not [8, 4, 1] ||
            !native[0].Code.AsSpan().SequenceEqual(code))
        {
            throw new InvalidOperationException("XDAT/XBCH/FSSM extraction mismatch.");
        }

        var bad = new byte[4];

        Write32(bad, 0, 0xbf820000); // branch, deliberately not implemented

        try
        {
            _ = Rdna2ScalarCompiler.Decode(bad);

            throw new InvalidOperationException("Unsupported branch accepted.");
        }
        catch (NotSupportedException)
        {
            // Explicit rejection is part of the supported compiler contract.
            //? Log or Write
        }

        try
        {
            _ = Rdna2ScalarCompiler.Decode(code.AsSpan(0, 16));

            throw new InvalidOperationException("Truncated literal accepted.");
        }
        catch (InvalidDataException)
        {
            //? Log or Write
        }

        try
        {
            _ = NativeProgramReader.ReadPart(fixture.AsSpan(0, fixture.Length - 1));

            throw new InvalidOperationException("Truncated XBCH accepted.");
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
            Write32(code, wordIndex * sizeof(uint), words[wordIndex]);
        }

        var instructions = Gfx10ControlFlow.Decode(code);

        if (instructions.Length != 5 || instructions[2].Target != 16 || Gfx10ControlFlow.CountBlocks(instructions) != 3
            ||
            !ScalarFlowCompiler.Lower(code).Contains("pc=(scc!=0u)?16u:12u", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("GFX10 reachable control-flow contract failed.");
        }

        // Conditional taken path points into the literal of the fallthrough instruction.
        Write32(code, 0, 0xbf840001);
        Write32(code, 4, 0xbe8003ff);
        Write32(code, 8, 0xbf810000);
        Write32(code, 12, 0xbf810000);

        try
        {
            _ = Gfx10ControlFlow.Decode(code);

            throw new InvalidOperationException("GFX10 branch into literal was accepted.");
        }
        catch (InvalidDataException)
        {
        }

        // RDNA2 vector literal and MIMG with one NSA word. These are boundary checks only.
        Write32(code, 0, 0x7e0002ff);
        Write32(code, 4, 0x12345678);
        Write32(code, 8, 0xf0000002);
        Write32(code, 12, 0);
        Write32(code, 16, 0);
        Write32(code, 20, 0xbf810000);
        instructions = Gfx10ControlFlow.Decode(code);

        if (instructions.Length != 3 || instructions[0].Bytes != 8 || instructions[1].Bytes != 12 ||
            instructions[1].Encoding != Gfx10Encoding.Mimg)
        {
            throw new InvalidOperationException("GFX10 variable-width instruction contract failed.");
        }

        try
        {
            _ = ScalarFlowCompiler.Lower(code);

            throw new InvalidOperationException("GFX10 vector/memory program was accepted by SALU lowering.");
        }
        catch (NotSupportedException)
        {
        }

        // v_mov_b32 v0, 1; v_add_nc_u32 v1, v0, v0; endpgm.
        Write32(code, 0, 0x7e000281);
        Write32(code, 4, 0x4a020100);
        Write32(code, 8, 0xbf810000);
        var waveSource = WaveRegisterCompiler.Lower(code.AsSpan(0, 12), true, 2);

        if (!waveSource.Contains("numthreads(64,1,1)", StringComparison.Ordinal) ||
            !waveSource.Contains("if(active)", StringComparison.Ordinal) ||
            !waveSource.Contains("vectorRegisters[1]=leftOperand+rightOperand", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("GFX10 wave-register lowering contract failed.");
        }

        Console.WriteLine(
            "GFX10 structural decode, branch boundaries and SALU/VALU register-wave lowering contracts passed.");
    }

    internal static byte[] MakeFixture(byte[] code)
    {
        const int record = 0x68;
        const int codeAt = record + 0x54 + 0x34;

        var payload = new byte[codeAt + code.Length];

        Write64(payload, 0, 6);

        foreach (var offset in new[] { 8, 16, 24, 32, 40, 48, 0x48, 0x60 })
        {
            Write64(payload, offset, 0xDEADBEEFDEADBEEF);
        }

        Write64(payload, 0x60, record);
        Write64(payload, record, codeAt);
        Write64(payload, record + 8, (ulong)code.Length);
        Write32(payload, record + 0x14, 32);
        Write32(payload, record + 0x50, 16);
        Write32(payload, record + 0x54 + 0x28, 8);
        Write32(payload, record + 0x54 + 0x2c, 4);
        Write32(payload, record + 0x54 + 0x30, 1);

        code.CopyTo(payload, codeAt);

        var raw = new byte[16 + payload.Length];

        "FSSM"u8.CopyTo(raw);

        Write32(raw, 4, 0x101);
        Write64(raw, 8, (ulong)payload.Length);

        payload.CopyTo(raw, 16);

        using var stream = new MemoryStream();

        using (var zip = new ZLibStream(stream, CompressionLevel.Fastest, true))
        {
            zip.Write(raw);
        }

        var compressed = stream.ToArray();
        var part = new byte[48 + 24 + compressed.Length];

        "XDAT"u8.CopyTo(part.AsSpan(24));

        Write32(part, 28, 1);
        Write32(part, 32, 0x24);
        Write32(part, 36, 0x0d);
        Write32(part, 40, 48);
        Write32(part, 44, (uint)(24 + compressed.Length));

        "XBCH"u8.CopyTo(part.AsSpan(48));

        Write32(part, 52, 3);
        Write64(part, 56, (ulong)compressed.Length);
        Write64(part, 64, (ulong)raw.Length);

        compressed.CopyTo(part, 72);

        return part;
    }

    private static void Write32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset, 4), value);
    }

    private static void Write64(byte[] data, int offset, ulong value)
    {
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset, 8), value);
    }
}
