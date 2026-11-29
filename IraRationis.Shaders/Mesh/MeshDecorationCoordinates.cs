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
    public static bool TryCreate(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials,
        ReadOnlySpan<byte> streamHeader, out MeshDecorationCoordinates coordinates)
    {
        coordinates = default;

        if (!MeshUvSelection.TryRead(constants, out var selection) ||
            !MeshStencilProjection.TryCreate(constants, materials, streamHeader, out var projection) ||
            !MeshVertexStreams.TryReadUvStream(streamHeader, selection.ProjectedStream, out var projected) ||
            !MeshVertexStreams.TryReadUvStream(streamHeader, selection.MaterialStream, out var material))
        {
            return false;
        }

        coordinates = new MeshDecorationCoordinates(projection, selection, projected, material);

        return true;
    }

    public bool TryGetVertex(ReadOnlySpan<byte> projected, ReadOnlySpan<byte> material, uint reference,
        out Vector4 position, out Vector3 materialUv, out Vector2 projectedUv)
    {
        position = default;
        materialUv = default;

        if (!Projection.TryProjectUv(projected, ProjectedStream, reference, out projectedUv))
        {
            return false;
        }

        var uv = projectedUv;

        if (!Selection.MaterialUsesProjectedCoordinates &&
            !MeshStencilProjection.TryReadUv(material, MaterialStream, reference, Projection.UvScale, out uv))
        {
            return false;
        }

        position = MeshStencilProjection.GetClipPosition(projectedUv);
        materialUv = new Vector3(uv, 1.0f);

        return float.IsFinite(position.X) && float.IsFinite(position.Y) &&
               float.IsFinite(materialUv.X) && float.IsFinite(materialUv.Y);
    }
}
