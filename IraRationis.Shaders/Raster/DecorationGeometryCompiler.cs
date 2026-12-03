/*
 * @file DecorationGeometryCompiler.cs
 * @description Supplies shared guest coordinate transforms for decoration pixel shaders.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

internal static class DecorationGeometryCompiler
{
    internal const string Source = """
        float DecorationProjectionDot(float2 uv, float3 row)
        {
            return mad(row.y, uv.y, mad(row.x, uv.x, row.z));
        }

        float2 ProjectDecorationCoordinates(float2 uv, float3 firstRow, float3 secondRow)
        {
            return float2(DecorationProjectionDot(uv, firstRow), DecorationProjectionDot(uv, secondRow));
        }

        float2 DivideDecorationCoordinates(float2 uv, float2 projected, float3 denominatorRow)
        {
            float inverse = rcp(DecorationProjectionDot(uv, denominatorRow));
            uint2 nonzero = uint2(projected != 0.0f) & uint(inverse != 0.0f);
            return asfloat(asuint(projected * inverse) & (0u - nonzero));
        }

        float2 ApplyDecorationPeriod(float2 uv, float2 period)
        {
            float2 lower = uv - period;
            float2 upper = uv + period;
            uv = float2(lower.x > 0.0f ? lower.x : uv.x, lower.y > 0.0f ? lower.y : uv.y);
            return float2(upper.x < 1.0f ? upper.x : uv.x, upper.y < 1.0f ? upper.y : uv.y);
        }

        """;
}
