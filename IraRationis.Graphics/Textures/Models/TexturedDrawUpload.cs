// /*
//  * @file TexturedDrawUpload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\Models\TexturedDrawUpload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures.Models;

internal sealed class TexturedDrawUpload(
    TextureSource transform,
    TextureSource texture,
    ulong table,
    ulong vertex,
    int vertexBytes,
    int capacity,
    nint host,
    nint textureHost,
    nint target)
{
    public readonly int Capacity = capacity;

    public readonly nint Host = host;

    public readonly ulong Table = table;

    public readonly nint Target = target;

    public readonly TextureSource Texture = texture;

    public readonly nint TextureHost = textureHost;

    public readonly TextureSource Transform = transform;

    public readonly ulong Vertex = vertex;

    public readonly int VertexBytes = vertexBytes;

    public int Phase;
}
