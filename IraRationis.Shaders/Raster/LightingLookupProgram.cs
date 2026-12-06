// /*
//  * @file LightingLookupProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\LightingLookupProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::16:12:01
//  */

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
