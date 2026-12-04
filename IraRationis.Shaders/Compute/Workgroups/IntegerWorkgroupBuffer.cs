/*
 * @file IntegerWorkgroupBuffer.cs
 * @description Identifies the staged range and native stride behind a workgroup descriptor.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct IntegerWorkgroupBuffer(int Start, int Words, uint Stride, bool Writable);
