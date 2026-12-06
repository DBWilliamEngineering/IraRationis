// /*
//  * @file DecorationGeometryCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\DecorationGeometryCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::13:12:12
//  */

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

                                   float DecorationSaturationMultiply(float left, float right)
                                   {
                                       return left == 0.0f || right == 0.0f ? 0.0f : left * right;
                                   }

                                   float3 DecorationSaturationScale(float3 value, float factor)
                                   {
                                       return float3(DecorationSaturationMultiply(value.x, factor),
                                           DecorationSaturationMultiply(value.y, factor), DecorationSaturationMultiply(value.z, factor));
                                   }

                                   float3 AdjustDecorationSaturation(float3 rgb, float multiplier)
                                   {
                                       float lowerGreenBlue = min(rgb.g, rgb.b);
                                       float upperGreenBlue = max(rgb.g, rgb.b);
                                       float middle = min(rgb.r, upperGreenBlue);
                                       float value = max(rgb.r, upperGreenBlue);
                                       float chroma = value - min(middle, lowerGreenBlue);
                                       float shift = rgb.r < upperGreenBlue
                                           ? (rgb.g < rgb.b ? 2.0f / 3.0f : -1.0f / 3.0f)
                                           : (rgb.g < rgb.b ? -1.0f : 0.0f);
                                       float hue = abs(mad(middle - lowerGreenBlue, rcp(mad(6.0f, chroma, 1.0e-10f)), shift));
                                       float saturation = DecorationSaturationMultiply(DecorationSaturationMultiply(chroma, rcp(value + 1.0e-10f)), multiplier);
                                       float3 ramp = saturate(float3(abs(mad(hue, 6.0f, -3.0f)) - 1.0f,
                                           2.0f - abs(mad(6.0f, hue, -2.0f)), 2.0f - abs(mad(6.0f, hue, -4.0f))));
                                       return DecorationSaturationScale(mad(ramp - 1.0f, saturation, 1.0f), value);
                                   }

                                   """;
}
