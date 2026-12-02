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
