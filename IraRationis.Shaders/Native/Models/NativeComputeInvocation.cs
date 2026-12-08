using System.Buffers.Binary;

namespace IraRationis.Shaders.Native.Models;

/// <summary>Hardware-initialized invocation registers, distinct from guest root arguments.</summary>
public readonly record struct NativeComputeInvocation(
    int UserScalarCount, int GroupX, int GroupY, int GroupZ, int GroupInfo,
    int ScratchOffset, int ThreadIdComponents, uint LocalBytes,
    uint ThreadsX, uint ThreadsY, uint ThreadsZ)
{
    private const int ControlOffset = 0x24;
    private const int MetadataSize = 0x34;

    public static bool TryRead(NativeProgram program, out NativeComputeInvocation invocation)
    {
        invocation = default;
        if (program.Stage != NativeShaderStage.Compute || program.StageMetadata.Length < MetadataSize
            || program.Threads is not [var x, var y, var z] || x == 0 || y == 0 || z == 0)
        {
            return false;
        }
        var metadata = program.StageMetadata.AsSpan();
        if (BinaryPrimitives.ReadUInt32LittleEndian(metadata[0x28..]) != x
            || BinaryPrimitives.ReadUInt32LittleEndian(metadata[0x2c..]) != y
            || BinaryPrimitives.ReadUInt32LittleEndian(metadata[0x30..]) != z)
        {
            return false;
        }
        var control = BinaryPrimitives.ReadUInt32LittleEndian(metadata[ControlOffset..]);
        var user = (int)((control >> 1) & 31u);
        var next = user;
        var groupX = Take(control, 7, ref next);
        var groupY = Take(control, 8, ref next);
        var groupZ = Take(control, 9, ref next);
        var info = Take(control, 10, ref next);
        var scratch = Take(control, 0, ref next);
        var components = (int)((control >> 11) & 3u) + 1;
        var local = ((control >> 15) & 0x1ffu) * 512u;
        if ((uint)next > program.ScalarRegisters || components > 3 || (uint)components > program.VectorRegisters)
        {
            return false;
        }
        invocation = new NativeComputeInvocation(user, groupX, groupY, groupZ, info, scratch,
            components, local, x, y, z);
        return true;
    }

    private static int Take(uint control, int bit, ref int next)
    {
        if ((control & (1u << bit)) == 0)
        {
            return -1;
        }
        return next++;
    }
}
