// SPDX-License-Identifier: GPL-3.0-or-later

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

    public nint DepthTarget
    {
        get;
        init;
    }
}
