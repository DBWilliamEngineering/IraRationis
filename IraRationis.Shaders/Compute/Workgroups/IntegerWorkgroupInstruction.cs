// /*
//  * @file IntegerWorkgroupInstruction.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\IntegerWorkgroupInstruction.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:28
//  */

/*
 * @file IntegerWorkgroupInstruction.cs
 * @description Couples GFX10 operands with a checked workgroup operation and resolved branch.
 * @author Damon William
 * @date 2026-12-03
 */

using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Semantics;

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct IntegerWorkgroupInstruction(
    IntegerWorkgroupOperation Operation,
    Gfx10Instruction Native,
    uint Literal,
    int Target)
{
    internal IntegerVectorOperation VectorOperation
    {
        get;

        init;
    }

    internal byte VectorArity
    {
        get;

        init;
    }
}
