// /*
//  * @file PlanarColorDrawUpload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\PlanarColorDrawUpload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed class PlanarColorDrawUpload(
    TextureSource transform,
    PlanarColorTextureBinding[] textures,
    ulong table,
    ulong vertex,
    int vertexBytes,
    int capacity,
    nint host,
    nint target,
    long targetGeneration,
    bool srgbTexture)
{
    public readonly int Capacity = capacity;

    public readonly nint Host = host;

    public readonly bool SrgbTexture = srgbTexture;

    public readonly ulong Table = table;

    public readonly nint Target = target;

    public readonly long TargetGeneration = targetGeneration;

    public readonly PlanarColorTextureBinding[] Textures = textures;

    public readonly TextureSource Transform = transform;

    public readonly ulong Vertex = vertex;

    public readonly int VertexBytes = vertexBytes;

    public int Phase;
}
