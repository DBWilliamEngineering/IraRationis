// /*
//  * @file RecordedUploadPage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\RecordedUploadPage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct RecordedUploadPage(
    nint Host,
    ulong GpuAddress,
    int UsedBytes);
