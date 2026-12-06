// /*
//  * @file VertexFetchField.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\VertexFetch\Models\VertexFetchField.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.VertexFetch.Models;

public readonly record struct VertexFetchField(
    uint HeaderOffset,
    uint Components);
