/*
 * @file CachedPipelineRange.cs
 * @description Describes a bounded guest memory range referenced by a cached pipeline.
 * @author Damon William
 * @date 2026-11-28
 */

namespace IraRationis.Graphics.Shaders.Models;

internal readonly record struct CachedPipelineRange(ulong Address, int ByteCount);
