// /*
//  * @file VertexFetchVertexUpload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\VertexFetchVertexUpload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Shaders.VertexFetch.Models;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed class VertexFetchVertexUpload(
    VertexFetchShaderPair pair,
    ulong address,
    uint first,
    uint count,
    nint host)
{
    public readonly ulong Address = address;

    public readonly uint Count = count;

    public readonly uint First = first;

    public readonly nint Host = host;

    public readonly VertexFetchShaderPair Pair = pair;

    public bool AlphaOnlyTarget;

    public int Phase;

    public nint Target;

    public bool TracksRecyclableSlice
    {
        get;

        init;
    }

    public uint DepthStencilPlanes { get; init; }

    public nint DepthTarget
    {
        get;

        init;
    }
}
