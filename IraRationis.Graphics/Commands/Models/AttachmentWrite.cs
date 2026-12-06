// /*
//  * @file AttachmentWrite.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\AttachmentWrite.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-29-2026::12:11:55
//  */

/*
 * @file AttachmentWrite.cs
 * @description Associates a whole attachment or selected subresources with a submitted segment.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct AttachmentWrite(
    int SegmentIndex,
    nint Resource,
    uint FirstSubresource = 0,
    uint SubresourceCount = 0,
    uint SubresourceStride = 0,
    uint DepthStencilPlanes = 0,
    bool CompleteCoverage = true);
