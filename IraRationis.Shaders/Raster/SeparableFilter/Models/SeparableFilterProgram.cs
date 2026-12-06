// /*
//  * @file SeparableFilterProgram.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\SeparableFilter\Models\SeparableFilterProgram.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::10:12:20
//  */

/*
 * @file SeparableFilterProgram.cs
 * @description Holds the decoded inputs and host source of a bounded separable sampling loop.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Raster.SeparableFilter.Models;

public sealed record SeparableFilterProgram(
    NativeResourceBinding Taps,
    NativeResourceBinding Image,
    NativeResourceBinding Parameters,
    int StepOffset,
    int TapLimit,
    string PixelSource)
{
    public const int TapBytes = 2 * sizeof(float);

    public const int MaximumTaps = 97;

    public const int GuestCountOffset = 2 * sizeof(uint);

    public const int GuestLodOffset = 30 * sizeof(uint);

    public const int MinimumGuestParameterBytes = GuestLodOffset + sizeof(float);

    public const int HostLodOffset = 2 * sizeof(uint);

    public const int HostHeaderBytes = 4 * sizeof(uint);

    public const int HostUploadBytes = HostHeaderBytes + ((MaximumTaps + 1) & ~1) * TapBytes;
}
