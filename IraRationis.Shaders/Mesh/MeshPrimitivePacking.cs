/*
 * @file MeshPrimitivePacking.cs
 * @description Decodes the packed triangle indices used by the captured mesh shader.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Shaders.Mesh;

public static class MeshPrimitivePacking
{
    public const int MaximumVertices = 128;
    public const int MaximumPrimitives = 128;
    private const uint IndexMask = 0x7F;

    // Verified against the native mesh program at 0x6EC-0x70C and 0x7D8-0x818.
    // High bits of the source word are ignored by the guest's three masks.
    public static bool TryDecodeTriangle(uint packed, int vertexCount, out (uint A, uint B, uint C) triangle)
    {
        triangle = (packed & IndexMask, (packed >> 7) & IndexMask, (packed >> 14) & IndexMask);

        if (vertexCount is >= 1 and <= MaximumVertices && triangle.A < (uint)vertexCount &&
            triangle.B < (uint)vertexCount && triangle.C < (uint)vertexCount)
        {
            return true;
        }

        triangle = default;

        return false;

    }

    public static void VerifyContract()
    {
        MeshletBuffer.VerifyContract();
        MeshVertexStreams.VerifyContract();
        MeshStencilProjection.VerifyContract();

        if (!TryDecodeTriangle(0xFFE00000U | 1U | (64U << 7) | (127U << 14), 128, out var triangle) ||
            triangle != (1U, 64U, 127U) || TryDecodeTriangle(127U << 14, 127, out _) ||
            TryDecodeTriangle(0, 0, out _) || TryDecodeTriangle(0, 129, out _) ||
            !TryDecodeTriangle(0, 1, out var zero) || zero != (0U, 0U, 0U))
        {
            throw new InvalidOperationException("Mesh primitive packing contract failed.");
        }
    }
}
