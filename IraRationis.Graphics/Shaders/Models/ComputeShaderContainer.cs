// /*
//  * @file ComputeShaderContainer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\ComputeShaderContainer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Shaders.Models;

internal sealed class ComputeShaderContainer(
    byte[] bytes)
{
    public readonly byte[] Bytes = bytes;

    public int IdentityCopyClassification;

    public int Inspected;

    public int References;

    public int RegionSampleClassification;

    public long UnsupportedComputeDispatches;
}
