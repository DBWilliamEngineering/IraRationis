/*
 * @file TextureSubresourceWriters.cs
 * @description Tracks the last submitted writer for selected subresources of one retained texture.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Resources.Models;

internal sealed class TextureSubresourceWriters(nint previousWholeWriter)
{
    internal Dictionary<uint, nint> Queues
    {
        get;
    } = new();

    internal nint PreviousWholeWriter
    {
        get;
    } = previousWholeWriter;
}
