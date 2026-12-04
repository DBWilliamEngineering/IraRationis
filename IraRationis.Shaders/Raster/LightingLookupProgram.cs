/*
 * @file LightingLookupProgram.cs
 * @description Associates a verified lighting shader identity with its host source and color export.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

public sealed record LightingLookupProgram(
    string Hash,
    string Name,
    string PixelSource,
    int ColorChannels);
