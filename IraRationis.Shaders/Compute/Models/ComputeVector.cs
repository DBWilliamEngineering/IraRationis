// /*
//  * @file ComputeVector.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\ComputeVector.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Compute.Models;

/// <summary>Four raw 32-bit lanes; floating-point values preserve their bit representation.</summary>
public readonly record struct ComputeVector(
    uint X,
    uint Y,
    uint Z,
    uint W)
{
    public uint Lane(
        int index)
    {
        return index switch
        {
            0 => X,
            1 => Y,
            2 => Z,
            3 => W,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(index))
        };
    }
}
