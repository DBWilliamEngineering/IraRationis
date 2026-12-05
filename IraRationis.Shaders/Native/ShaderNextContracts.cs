/*
 * @file ShaderNextContracts.cs
 * @description Checks native shader control flow, scalar arithmetic, bindings, and execution masks.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Shaders.Native;

internal static class ShaderNextContracts
{
    internal static void Verify()
    {
        // s_getpc_b64 s[0:1]; s_add_u32 s0,s0,literal(+20); s_addc_u32 s1,s1,0;
        // s_setpc_b64 s[0:1]; unreachable invalid dword; endpgm at byte 24.
        uint[] words =
            [0xbe801f00, 0x8000ff00, 20, 0x82018001, 0xbe802000, 0xffffffff, 0xbf810000];

        var code = Bytes(words);
        var decoded = Gfx10ControlFlow.Decode(code);

        if (decoded.Length != 5 || decoded[3].Flow != Gfx10Flow.Jump || decoded[3].Target != 24)
        {
            throw new InvalidOperationException("PC-relative indirect jump contract failed.");
        }

        words[3] = 0x82018101; // high dword is not the sign extension of the low literal

        ExpectRefused(Bytes(words));

        words[3] = 0x82018001;
        words[4] = 0xbe802100; // SWAPPC has link-register effects and no verified return contract

        ExpectRefused(Bytes(words));

        // s_mov_b64 s[2:3], s[0:1]; s_xor_b64 s[4:5], s[2:3],s[0:1]; endpgm.
        var source =
            ScalarFlowCompiler.Lower(Bytes([0xbe820400, 0x89840002, 0xbf810000]));

        if (!source.Contains("scalarRegisters[2]=sourceLow; scalarRegisters[3]=sourceHigh", StringComparison.Ordinal) ||
            !source.Contains("uint2 result=leftOperand^rightOperand", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SALU pair lowering contract failed.");
        }

        // signed add, signed subtract, carry and borrow, multiply must preserve SCC correctly.
        source = ScalarFlowCompiler.Lower(
            Bytes([0x81008180, 0x81808180, 0x82008180, 0x82808180, 0x93008180, 0xbf810000]));

        if (!source.Contains("~(leftOperand^rightOperand)&(leftOperand^result)", StringComparison.Ordinal) ||
            !source.Contains("(leftOperand-rightOperand)<scc", StringComparison.Ordinal)
            || !source.Contains("uint result=leftOperand*rightOperand", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SALU carry and overflow lowering contract failed.");
        }

        source =
            ScalarFlowCompiler.Lower(Bytes([0xb382fffe, 0xb682fffe, 0xbe830ba8, 0xbf810000]));

        if (!source.Contains("asint(scalarRegisters[2])<asint(0xFFFFFFFEu)", StringComparison.Ordinal) ||
            !source.Contains("scalarRegisters[2]<0x0000FFFEu", StringComparison.Ordinal) ||
            !source.Contains("scalarRegisters[3]=reversebits(40u)", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SALU immediate signedness or bit reversal contract failed.");
        }

        const uint addImmediateToFirstRegister = 0xb7810001;
        const uint multiplySecondRegisterByNegativeTwo = 0xb802fffe;
        const uint moveNegativeFourToThirdRegisterIfScc = 0xb103fffc;
        const uint compareRegisterPairsForEquality = 0xbf120604;
        const uint compareHighWordFirstBitToOne = 0xbf0fa004;
        const uint compareBitWithLiteralIndex = 0xbf0cff06;
        const uint endProgram = 0xbf810000;

        source = ScalarFlowCompiler.Lower(Bytes([
            addImmediateToFirstRegister, multiplySecondRegisterByNegativeTwo, moveNegativeFourToThirdRegisterIfScc,
            compareRegisterPairsForEquality, compareHighWordFirstBitToOne, compareBitWithLiteralIndex, 64, endProgram
        ]));

        if (!source.Contains("scc=((~(previous^immediate)&(previous^sum))&0x80000000u)!=0u", StringComparison.Ordinal)
            ||
            !source.Contains("scalarRegisters[2]*=0xFFFFFFFEu", StringComparison.Ordinal) ||
            !source.Contains("if(scc!=0u) scalarRegisters[3]=0xFFFFFFFCu", StringComparison.Ordinal) ||
            !source.Contains(
                "all(uint2(scalarRegisters[4],scalarRegisters[5])==uint2(scalarRegisters[6],scalarRegisters[7]))",
                StringComparison.Ordinal) ||
            !source.Contains("uint bitOffset=32u&63u", StringComparison.Ordinal) ||
            !source.Contains("bitSource[bitOffset>>5]>>(bitOffset&31u)", StringComparison.Ordinal) ||
            !source.Contains("uint bitOffset=0x00000040u&31u", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("SALU immediate arithmetic or register comparison contract failed.");
        }

        // v_lshl_add_u32 v0, 1, 2, 3 (modifier-free VOP3A), endpgm.
        var vector = WaveRegisterCompiler.Lower(Bytes([0xd7460000, 0x020d0481, 0xbf810000]), true, 1);

        if (!vector.Contains("(firstOperand<<(secondOperand&31u))+thirdOperand", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("VOP3 integer lowering contract failed.");
        }

        // v_readfirstlane_b32 s0,v0; s_endpgm. High-half EXEC selection must remain visible.
        var laneSource =
            WaveRegisterCompiler.Lower(Bytes([0x7e000500, 0xbf810000]), true, 1);

        if (!laneSource.Contains("32u+firstbitlow(execMask.y)", StringComparison.Ordinal) ||
            !laneSource.Contains("GroupMemoryBarrierWithGroupSync()", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Logical wave64 cross-half read contract failed.");
        }

        NativeBindingContracts.Verify();
        // Exact instruction from the reported mesh shader: s_mov_b64 s[18:19],exec.
        var exec =
            WaveRegisterCompiler.Lower(Bytes([0xbe92047e, 0xbf810000]), true, 1);

        if (!exec.Contains("scalarRegisters[18]=result.x; scalarRegisters[19]=result.y;", StringComparison.Ordinal) ||
            !exec.Contains("uint2 result=execMask;", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Logical EXEC snapshot contract failed.");
        }

        // Save, narrow EXEC through CMPX, restore. Readfirstlane must use the current mask.
        exec =
            WaveRegisterCompiler.Lower(Bytes([0xbe92047e, 0x7da20080, 0xbe800412, 0xbefe0412, 0xbf810000]), true, 1);

        if (!exec.Contains("MaskBallot=ballot", StringComparison.Ordinal) ||
            !exec.Contains("execMask=result;", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Logical EXEC mask mutation contract failed.");
        }

        exec = WaveRegisterCompiler.Lower(Bytes([0x7c2a00ff, 0x3f800000, 0x7c3200f2, 0xbf810000]), true, 1);

        if (!exec.Contains("float left=asfloat(0x3F800000u);", StringComparison.Ordinal) ||
            !exec.Contains("active && (left<right || left>right)", StringComparison.Ordinal) ||
            !exec.Contains("active && (unordered || left<right)", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Logical EXEC floating comparisons lost literal or unordered semantics.");
        }

        LogicalVccProbe.Verify();

        Console.WriteLine(
            "Shader control flow, scalar arithmetic, register comparison, and EXEC contracts passed (CPU only).");
    }

    private static byte[] Bytes(ReadOnlySpan<uint> words)
    {
        var bytes = new byte[words.Length * sizeof(uint)];

        for (var wordIndex = 0; wordIndex < words.Length; wordIndex++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(wordIndex * sizeof(uint), sizeof(uint)),
                words[wordIndex]);
        }

        return bytes;
    }

    private static void ExpectRefused(byte[] bytes)
    {
        try
        {
            _ = Gfx10ControlFlow.Decode(bytes);
        }
        catch (NotSupportedException)
        {
            return;
        }

        throw new InvalidOperationException("Unverified indirect transfer accepted.");
    }
}
