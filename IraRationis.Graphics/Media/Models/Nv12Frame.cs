// /*
//  * @file Nv12Frame.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Media\Models\Nv12Frame.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Media.Models;

internal sealed class Nv12Frame
{
    public nint CopyAllocator, CopyList;

    public ulong FenceValue;

    public nint Texture, Upload, Output, Heap, Buffer, Allocator, List;

    public nint UploadAddress;

    public bool UploadMapped;
}
