/*
 * @file HeapRelocationInterval.cs
 * @description Represents the exclusive word range occupied by a relocation input or destination.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

internal readonly record struct HeapRelocationInterval(int Start, int End);
