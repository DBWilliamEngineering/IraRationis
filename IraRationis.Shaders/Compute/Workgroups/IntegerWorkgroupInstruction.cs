/*
 * @file IntegerWorkgroupInstruction.cs
 * @description Couples GFX10 operands with a checked workgroup operation and resolved branch.
 * @author Damon William
 * @date 2026-12-03
 */

using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct IntegerWorkgroupInstruction(
    IntegerWorkgroupOperation Operation,
    Gfx10Instruction Native,
    uint Literal,
    int Target);
