// /*
//  * @file MeshDecorationCoordinates.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshDecorationCoordinates.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file MeshDecorationCoordinates.cs
 * @description Produces the two verified UV interpolants and clip position for decoration geometry.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Numerics;

namespace IraRationis.Shaders.Mesh;

public readonly record struct MeshDecorationCoordinates(
    MeshStencilProjection Projection,
    MeshUvSelection Selection,
    MeshVertexStream ProjectedStream,
    MeshVertexStream MaterialStream)
{
    public static bool TryCreate(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> streamHeader,
        out MeshDecorationCoordinates coordinates)
    {
        coordinates = default(MeshDecorationCoordinates);

        if (!MeshUvSelection.TryRead(
                constants: constants,
                selection: out var selection)
            || !MeshStencilProjection.TryCreate(
                constants: constants,
                materials: materials,
                header: streamHeader,
                projection: out var projection)
            || !MeshVertexStreams.TryReadUvStream(
                header: streamHeader,
                streamIndex: selection.ProjectedStream,
                stream: out var projected)
            || !MeshVertexStreams.TryReadUvStream(
                header: streamHeader,
                streamIndex: selection.MaterialStream,
                stream: out var material))
        {
            return false;
        }

        coordinates = new MeshDecorationCoordinates(
            Projection: projection,
            Selection: selection,
            ProjectedStream: projected,
            MaterialStream: material);

        return true;
    }

    public bool TryGetVertex(
        ReadOnlySpan<byte> projected,
        ReadOnlySpan<byte> material,
        uint reference,
        out Vector4 position,
        out Vector3 materialUv,
        out Vector2 projectedUv)
    {
        position = default(Vector4);
        materialUv = default(Vector3);

        if (!Projection.TryProjectUv(
                stream: projected,
                descriptor: ProjectedStream,
                reference: reference,
                uv: out projectedUv))
        {
            return false;
        }

        var uv = projectedUv;

        if (!Selection.MaterialUsesProjectedCoordinates
            && !MeshStencilProjection.TryReadUv(
                stream: material,
                descriptor: MaterialStream,
                reference: reference,
                scale: Projection.UvScale,
                uv: out uv))
        {
            return false;
        }

        position = MeshStencilProjection.GetClipPosition(uv: projectedUv);

        materialUv = new Vector3(
            value: uv,
            z: 1.0f);

        return float.IsFinite(f: position.X)
            && float.IsFinite(f: position.Y)
            && float.IsFinite(f: materialUv.X)
            && float.IsFinite(f: materialUv.Y);
    }
}
