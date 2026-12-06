// /*
//  * @file NativeProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\NativeProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Native;

public sealed record NativeProgram(
    NativeShaderStage Stage,
    bool Wave64,
    uint VectorRegisters,
    uint ScalarRegisters,
    uint LocalBytes,
    byte[] RootLayout,
    byte[] UsedResources,
    uint[]? Threads,
    byte[] Code)
{
    public byte[] StageMetadata
    {
        get;

        init;
    } = [];
}
