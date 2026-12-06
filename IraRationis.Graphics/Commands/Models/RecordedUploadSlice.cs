// /*
//  * @file RecordedUploadSlice.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\RecordedUploadSlice.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct RecordedUploadSlice(
    nint Host,
    ulong GpuAddress,
    int Offset);
