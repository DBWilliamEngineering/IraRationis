// /*
//  * @file SeparableFilterPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\SeparableFilterPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::10:12:46
//  */

/*
 * @file SeparableFilterPipeline.cs
 * @description Holds a translated filter and its retained host pipeline handles.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Raster.SeparableFilter.Models;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record SeparableFilterPipeline(
    nint Root,
    nint State,
    SeparableFilterProgram Program);
