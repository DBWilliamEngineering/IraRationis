using System.Buffers.Binary;
using IraRationis.Shaders.Native.Dataflow;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Native.Lowering;

public static class NativeIntegerLaneContracts
{
    public static void Verify()
    {
        RegisterSsaContracts.Verify();
        NativeRasterLaneContracts.Verify();
        VerifyEmission(LoopSource(), true);
        VerifyEmission(LoopSource(14), true);
        VerifyEmission(LoopSource(13), true);
        VerifyEmission(DiamondSource(), true);
        VerifyEmission(OverflowSource(), false);
        VerifyEmission(OverflowSource(3), false);
        VerifyEmission(SameSuccessorSource(), true);
        VerifyEmission(EntryConditionSource(), true);
        ExpectRefused([0x7e000301, 0xbf810000], [0], [103]); // v_mov v0,v1 without v1 input
        ExpectRefused([0xbf880000, 0xbf810000], [0], [0]); // EXEC-dependent branch
        ExpectRefused([0xbe800300, 0xbf810000], [1], [0]); // missing s0 input
        ExpectRefused([0xbf810000], [0], [1]); // uninitialized export
        ExpectRefused([0xbf9f0000], [0], [0]); // no valid program end
        VerifyInvocation();
    }

    public static string LoopSource(int instructionBudget = 128)
    {
        // s0 is invocation count, s1 is accumulator. Loop: s1 += 1; s0 -= 1;
        // s_cmp_lg_u32 s0,0; s_cbranch_scc1 loop. v0=v0+s1; return s0,s1,v0,SCC.
        uint[] words = [0x80018101, 0x80808100, 0xbf078000, 0xbf85fffc, 0x4a000001, 0xbf810000];
        return NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, [0, 1, 103], [0, 1, 103, 102], instructionBudget);
    }

    public static string DiamondSource()
    {
        // s_cmp_eq_u32 s0,0; branch if equal; s1=7; jump join; s1=9;
        // v0=v0+s1; s_endpgm. Both paths have independent definitions of s1.
        uint[] words = [0xbf068000, 0xbf850002, 0xbe810387, 0xbf820001, 0xbe810389, 0x4a000001, 0xbf810000];
        return NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, [0, 103], [1, 103, 102], 32);
    }

    public static string OverflowSource(int instructionBudget = 16)
    {
        // s_add_u32 s0,s0,1 then s_addc_u32 s1,s1,0, carry from the first addition.
        // v0=v0+s1. Output the actual final SCC as well as registers.
        uint[] words = [0x80008100, 0x82018001, 0x4a000001, 0xbf810000];
        return NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, [0, 1, 103], [0, 1, 103, 102], instructionBudget);
    }

    public static string SameSuccessorSource()
    {
        // The taken and fallthrough edges both target endpgm. There is one
        // physical SSA edge but both SCC outcomes are architecturally observable.
        uint[] words = [0xbf068000, 0xbf850000, 0xbf810000];
        return NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, [0], [0, 102], 3);
    }

    public static string EntryConditionSource()
    {
        // Test validity of the caller-supplied SCC before executing any native
        // instructions. A non-boolean SCC must leave the output payload poisoned.
        uint[] words = [0xbf850000, 0xbf810000];
        return NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, [102], [102], 2);
    }

    private static void VerifyEmission(string source, bool controlFlow)
    {
        if (source.Contains("switch(", StringComparison.Ordinal)
            || source.Contains("ExecuteLane(", StringComparison.Ordinal)
            || source.Contains("out uint", StringComparison.Ordinal)
            || source.Contains("return false", StringComparison.Ordinal)
            || source.Contains("return true", StringComparison.Ordinal)
            || source.Contains("[loop] while(", StringComparison.Ordinal) != controlFlow
            || !source.Contains("uint laneOutput0=0u;", StringComparison.Ordinal)
            || !source.Contains("uint laneEdge", StringComparison.Ordinal)
            || !source.Contains("laneStatus=1u;", StringComparison.Ordinal)
            || !source.Contains("if(laneStatus==1u)", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Lane SSA inline stage emission contract failed.");
        }
    }

    private static void VerifyInvocation()
    {
        var metadata = new byte[0x34];
        // 5 user SGPRs, Y/Z only, group info, scratch, XYZ thread IDs, 1024 bytes LDS.
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x24),
            1u | (5u << 1) | (1u << 8) | (1u << 9) | (1u << 10) | (2u << 11) | (2u << 15));
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x28), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x2c), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x30), 2);
        var program = new NativeProgram(NativeShaderStage.Compute, false, 4, 9, 1024, [], [], [8, 4, 2], [])
        {
            StageMetadata = metadata
        };
        if (!NativeComputeInvocation.TryRead(program, out var layout)
            || layout.UserScalarCount != 5 || layout.GroupX != -1 || layout.GroupY != 5 || layout.GroupZ != 6
            || layout.GroupInfo != 7 || layout.ScratchOffset != 8 || layout.ThreadIdComponents != 3 || layout.LocalBytes != 1024
            || NativeComputeInvocation.TryRead(program with { ScalarRegisters = 8 }, out _)
            || NativeComputeInvocation.TryRead(program with { VectorRegisters = 2 }, out _)
            || NativeComputeInvocation.TryRead(program with { Threads = [4, 4, 2] }, out _))
        {
            throw new InvalidOperationException("Compute hardware invocation ABI contract failed.");
        }
    }

    private static void ExpectRefused(uint[] words, int[] inputs, int[] outputs)
    {
        try
        {
            _ = NativeIntegerLaneCompiler.LowerComputeProbe(Bytes(words), 2, inputs, outputs, 32);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }
        throw new InvalidOperationException("Unsupported or unbound lane program admitted.");
    }

    private static byte[] Bytes(ReadOnlySpan<uint> words)
    {
        var result = new byte[checked(words.Length * sizeof(uint))];
        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(index * sizeof(uint)), words[index]);
        }
        return result;
    }
}
