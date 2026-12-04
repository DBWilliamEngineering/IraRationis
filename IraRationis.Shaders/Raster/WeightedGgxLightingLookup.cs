/*
 * @file WeightedGgxLightingLookup.cs
 * @description Lowers the reflectance lookup that normalizes GGX samples by their accumulated light weight.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

internal static class WeightedGgxLightingLookup
{
    internal const string PixelSource = LightingLookupSampling.Source + """
                                                                        float4 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0
                                                                        {
                                                                            float inverseW = rcp(uv.w);
                                                                            float view = uv.x * inverseW;
                                                                            float roughness = uv.y * inverseW;
                                                                            float tangent = sqrt(mad(-view, view, 1.0f));
                                                                            float distribution = mad(roughness, roughness, 1.0f) * mad(roughness, roughness, -1.0f);
                                                                            precise float fresnel = 0.0f;
                                                                            precise float specular = 0.0f;
                                                                            precise float totalLight = 0.0f;

                                                                            [loop] for (uint index = 0u; index < SampleCount; index++)
                                                                            {
                                                                                float coordinate = SampleCoordinate(index);
                                                                                float inverse = rcp(mad(distribution, coordinate, 1.0f));
                                                                                float cosHalf = sqrt(saturate((1.0f - coordinate) * inverse));
                                                                                float sinHalf = sqrt(saturate(mad(-(1.0f - coordinate), inverse, 1.0f)));
                                                                                float viewHalf = mad(tangent, sinHalf * sin(Azimuth(index)), view * cosHalf);
                                                                                float light = saturate(mad(2.0f * viewHalf, cosHalf, -view));
                                                                                totalLight += light;
                                                                                specular = mad(saturate(viewHalf), light, specular);
                                                                                float oneMinusHalf = saturate(1.0f - viewHalf);
                                                                                float square = oneMinusHalf * oneMinusHalf;
                                                                                fresnel = mad(square * square, oneMinusHalf * light, fresnel);
                                                                            }

                                                                            float normalization = rcp(totalLight);
                                                                            return float4(HalfTowardZero(fresnel * normalization), HalfTowardZero(specular * normalization), 0.0f, 1.0f);
                                                                        }
                                                                        """;
}
